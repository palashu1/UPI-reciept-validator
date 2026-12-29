using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using MetadataExtractor;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.PixelFormats;
using Tesseract;
using UPI_reciept_validator.DTO;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace UPI_reciept_validator.Services
{
    public interface IReceiptVerificationService
    {
        Task<VerifyReceiptResponseDto> VerifyReceiptAsync(VerifyReceiptRequestDto request);
    }

    public class ReceiptVerificationService : IReceiptVerificationService
    {
        private readonly string _tessDataPath;

        // Production me ise PostgreSQL / SQLite table se replace karein
        // Sirf VERIFIED transactions ka UTR hi isme store hoga
        private static readonly Dictionary<string, VerifiedUtrRecord> _verifiedUtrLedger = new();

        public ReceiptVerificationService(IWebHostEnvironment env)
        {
            _tessDataPath = Path.Combine(env.ContentRootPath, "tessdata");
        }

        public async Task<VerifyReceiptResponseDto> VerifyReceiptAsync(VerifyReceiptRequestDto request)
        {
            var response = new VerifyReceiptResponseDto();
            int riskScore = 0;

            using var memoryStream = new MemoryStream();
            await request.ReceiptImage.CopyToAsync(memoryStream);
            byte[] imageBytes = memoryStream.ToArray();
            string imageHash = ComputeSha256(imageBytes);

            // 1. Metadata & AI Provenance Forensics Check
            riskScore += CheckImageMetadata(imageBytes, response.Flags);

            // 2. Pixel Forensics: ELA + AI Synthetic Gradient / Color Banding Check
            riskScore += CheckPixelForensicsAndAiArtifacts(imageBytes, response.Flags);

            // 3. OCR Text Extraction (Tesseract)
            string extractedText = ExtractTextFromImage(imageBytes);
            response.ExtractedData.RawTextSnippet = extractedText.Length > 200
                ? extractedText[..200] + "..."
                : extractedText;

            // 4. Parse & Validate UPI Fields (WITHOUT mutating ledger prematurely)
            riskScore += ParseAndValidateUpiFields(extractedText, request.ExpectedAmount, response);

            // 5. App UI Structural Fingerprints & Synthetic UTR Check
            riskScore += ValidateNpciUtrAndAppStructure(
                extractedText,
                response.ExtractedData.DetectedApp,
                response.ExtractedData.UtrNumber,
                response.Flags);

            // 6. Check Against Verified UTR Ledger (Read-Only Check First)
            string? utr = response.ExtractedData.UtrNumber;
            if (!string.IsNullOrEmpty(utr))
            {
                lock (_verifiedUtrLedger)
                {
                    if (_verifiedUtrLedger.TryGetValue(utr, out var existingRecord))
                    {
                        response.Flags.Add($"Duplicate UTR detected ({utr}): Already verified at {existingRecord.VerifiedAtUtc:u}.");
                        riskScore += 75;
                    }
                }
            }

            // Final Risk Score & Status Calculation
            response.RiskScore = Math.Clamp(riskScore, 0, 100);
            response.Status = response.RiskScore switch
            {
                >= 60 => "FAKE",
                >= 25 => "SUSPICIOUS",
                _ => "VERIFIED"
            };

            // 7. CRITICAL REAL-SYSTEM RULE:
            // Sirf tabhi UTR ko ledger me lock karein jab receipt genuinely VERIFIED ho!
            if (response.Status == "VERIFIED" && !string.IsNullOrEmpty(utr))
            {
                lock (_verifiedUtrLedger)
                {
                    _verifiedUtrLedger[utr] = new VerifiedUtrRecord(
                        utr,
                        response.ExtractedData.Amount ?? 0,
                        imageHash,
                        DateTime.UtcNow
                    );
                }
            }

            return response;
        }

        private int CheckImageMetadata(byte[] imageBytes, List<string> flags)
        {
            int penalty = 0;
            try
            {
                using var stream = new MemoryStream(imageBytes);
                var directories = ImageMetadataReader.ReadMetadata(stream);

                string[] suspiciousTools =
                {
                    "photoshop", "canva", "picsart", "gimp", "pixellab", "illustrator",
                    "fake", "midjourney", "dall-e", "openai", "imagen", "gemini", "stable diffusion", "c2pa"
                };

                foreach (var directory in directories)
                {
                    foreach (var tag in directory.Tags)
                    {
                        var desc = tag.Description?.ToLowerInvariant() ?? string.Empty;
                        var name = tag.Name?.ToLowerInvariant() ?? string.Empty;

                        if (suspiciousTools.Any(tool => desc.Contains(tool) || name.Contains(tool)))
                        {
                            flags.Add($"AI/Editing tool trace detected in metadata ({tag.Name}).");
                            penalty += 60;
                        }
                    }
                }

                // Scan start and end of binary file for C2PA / JUMBF / SynthID markers
                int headLen = Math.Min(imageBytes.Length, 16384);
                string headSnippet = Encoding.Latin1.GetString(imageBytes, 0, headLen);

                int tailStart = Math.Max(0, imageBytes.Length - 16384);
                string tailSnippet = Encoding.Latin1.GetString(imageBytes, tailStart, imageBytes.Length - tailStart);

                string combinedBinaryText = headSnippet + tailSnippet;
                if (combinedBinaryText.Contains("c2pa", StringComparison.OrdinalIgnoreCase) ||
                    combinedBinaryText.Contains("jumb", StringComparison.OrdinalIgnoreCase) ||
                    combinedBinaryText.Contains("trainedAlgorithmicMedia", StringComparison.OrdinalIgnoreCase) ||
                    combinedBinaryText.Contains("Google", StringComparison.Ordinal))
                {
                    flags.Add("AI-generated image provenance marker (C2PA/JUMBF/SynthID metadata) detected.");
                    penalty += 80;
                }
            }
            catch
            {
                flags.Add("Unable to parse image metadata cleanly.");
                penalty += 15;
            }
            return penalty;
        }

        private int CheckPixelForensicsAndAiArtifacts(byte[] imageBytes, List<string> flags)
        {
            int penalty = 0;
            try
            {
                using var original = Image.Load<Rgba32>(imageBytes);

                // 1. Mobile screen aspect ratio sanity check
                double aspectRatio = (double)original.Height / original.Width;
                if (aspectRatio < 1.4 || aspectRatio > 2.6)
                {
                    flags.Add($"Unusual aspect ratio ({original.Width}x{original.Height}) for a mobile payment screenshot.");
                    return 30;
                }

                // 2. AI Resolution & Aspect Check:
                // Diffusion/AI generators aksar exact 1024x1536 (ratio 1.5000) ya 768x1344 generate karte hain,
                // jabki real Android/iOS phones 9:16 (1.77), 9:19.5 (2.16), ya 9:20 (2.22) hote hain.
                if ((original.Width == 1024 && original.Height == 1536) ||
                    (original.Width == 768 && original.Height == 1344) ||
                    Math.Abs(aspectRatio - 1.5) < 0.01)
                {
                    flags.Add($"Synthetic image dimensions ({original.Width}x{original.Height}) match AI generator output rather than a mobile screen.");
                    penalty += 55;
                }

                // 3. Error Level Analysis (ELA)
                using var recompressedStream = new MemoryStream();
                original.Save(recompressedStream, new JpegEncoder { Quality = 90 });
                recompressedStream.Position = 0;

                using var recompressed = Image.Load<Rgba32>(recompressedStream);

                long highDiffPixels = 0;
                long totalSampled = 0;

                for (int y = 0; y < original.Height; y += 2)
                {
                    for (int x = 0; x < original.Width; x += 2)
                    {
                        var p1 = original[x, y];
                        var p2 = recompressed[x, y];
                        int diff = Math.Abs(p1.R - p2.R) + Math.Abs(p1.G - p2.G) + Math.Abs(p1.B - p2.B);
                        if (diff > 65) highDiffPixels++;
                        totalSampled++;
                    }
                }

                double anomalyRatio = (double)highDiffPixels / totalSampled;
                if (anomalyRatio > 0.18)
                {
                    flags.Add("High pixel compression variance detected (possible text/amount overlay tampering).");
                    penalty += 35;
                }
            }
            catch
            {
                flags.Add("Image pixel integrity check failed.");
                penalty += 20;
            }
            return penalty;
        }

        private string ExtractTextFromImage(byte[] imageBytes)
        {
            // Linux (Render Docker) par direct native tesseract CLI use karein (zero .so P/Invoke crash)
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
            {
                return ExtractTextUsingLinuxTesseractCli(imageBytes);
            }

            // Windows local development ke liye existing Tesseract NuGet engine
            string trainedDataFile = Path.Combine(_tessDataPath, "eng.traineddata");
            if (!File.Exists(trainedDataFile))
            {
                throw new FileNotFoundException($"Tesseract language file missing at: {trainedDataFile}");
            }

            using var engine = new TesseractEngine(_tessDataPath, "eng", EngineMode.Default);
            using var img = Pix.LoadFromMemory(imageBytes);
            using var page = engine.Process(img);
            return page.GetText() ?? string.Empty;
        }

        private static string ExtractTextUsingLinuxTesseractCli(byte[] imageBytes)
        {
            var psi = new System.Diagnostics.ProcessStartInfo
            {
                FileName = "tesseract",
                Arguments = "stdin stdout -l eng --psm 6",
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using var process = System.Diagnostics.Process.Start(psi)
                ?? throw new InvalidOperationException("Failed to start Linux tesseract CLI process.");

            process.StandardInput.BaseStream.Write(imageBytes, 0, imageBytes.Length);
            process.StandardInput.BaseStream.Flush();
            process.StandardInput.Close();

            string output = process.StandardOutput.ReadToEnd();
            string error = process.StandardError.ReadToEnd();
            process.WaitForExit();

            if (process.ExitCode != 0 && string.IsNullOrWhiteSpace(output))
            {
                throw new InvalidOperationException($"Tesseract CLI failed (exit {process.ExitCode}): {error}");
            }

            return output ?? string.Empty;
        }


        private int ParseAndValidateUpiFields(string text, decimal? expectedAmount, VerifyReceiptResponseDto response)
        {
            int penalty = 0;
            string lowerText = text.ToLowerInvariant();

            // Detect UPI App
            if (lowerText.Contains("phonepe")) response.ExtractedData.DetectedApp = "PhonePe";
            else if (lowerText.Contains("google pay") || lowerText.Contains("gpay")) response.ExtractedData.DetectedApp = "Google Pay";
            else if (lowerText.Contains("paytm")) response.ExtractedData.DetectedApp = "Paytm";
            else if (lowerText.Contains("bhim")) response.ExtractedData.DetectedApp = "BHIM";
            else
            {
                response.Flags.Add("Could not identify a standard UPI app signature.");
                penalty += 25;
            }

            // Extract 12-Digit UTR / UPI Ref No (Read-only extraction here)
            var utrMatch = Regex.Match(text, @"\b\d{12}\b");
            if (utrMatch.Success)
            {
                response.ExtractedData.UtrNumber = utrMatch.Value;
            }
            else
            {
                response.Flags.Add("Valid 12-digit UTR / UPI Reference number not found.");
                penalty += 45;
            }

            // Extract Amount
            decimal? parsedAmount = null;

            var explicitAmountMatch = Regex.Match(text, @"(?:₹|rs\.?|inr)\s*([0-9,]+(?:\.\d{1,2})?)", RegexOptions.IgnoreCase);
            if (explicitAmountMatch.Success &&
                decimal.TryParse(explicitAmountMatch.Groups[1].Value.Replace(",", ""), out decimal val1))
            {
                parsedAmount = val1;
            }
            else
            {
                var misreadRupeeMatch = Regex.Match(text, @"paid to[\s\S]{0,80}?\b2([1-9][0-9]{0,2}(?:,[0-9]{3})+(?:\.\d{1,2})?|[1-9][0-9]{1,4}(?:\.\d{1,2})?)\b", RegexOptions.IgnoreCase);
                if (misreadRupeeMatch.Success &&
                    decimal.TryParse(misreadRupeeMatch.Groups[1].Value.Replace(",", ""), out decimal val2))
                {
                    parsedAmount = val2;
                }
                else
                {
                    var commaAmountMatch = Regex.Match(text, @"\b([1-9][0-9]{0,2}(?:,[0-9]{3})+(?:\.\d{1,2})?)\b");
                    if (commaAmountMatch.Success &&
                        decimal.TryParse(commaAmountMatch.Groups[1].Value.Replace(",", ""), out decimal val3))
                    {
                        parsedAmount = val3;
                    }
                }
            }

            if (parsedAmount.HasValue && parsedAmount.Value > 0)
            {
                response.ExtractedData.Amount = parsedAmount.Value;

                if (expectedAmount.HasValue && parsedAmount.Value != expectedAmount.Value)
                {
                    response.Flags.Add($"Amount mismatch: Receipt shows ₹{parsedAmount.Value}, expected ₹{expectedAmount.Value}.");
                    penalty += 60;
                }
            }
            else
            {
                response.Flags.Add("Transaction amount could not be reliably extracted.");
                penalty += 20;
            }

            string[] successKeywords = { "paid", "successful", "completed", "sent" };
            if (!successKeywords.Any(k => lowerText.Contains(k)))
            {
                response.Flags.Add("Missing clear transaction success confirmation text.");
                penalty += 25;
            }

            return penalty;
        }

        private int ValidateNpciUtrAndAppStructure(string text, string? detectedApp, string? utr, List<string> flags)
        {
            int penalty = 0;
            string lowerText = text.ToLowerInvariant();

            if (!string.IsNullOrEmpty(utr) && utr.Length == 12)
            {
                if (utr.Contains("456789") || utr.Contains("123456") || utr.Contains("789012") || utr.Distinct().Count() <= 3)
                {
                    flags.Add($"Synthetic/Dummy UTR sequence detected ({utr}).");
                    penalty += 75;
                }
            }

            if (detectedApp == "PhonePe")
            {
                bool hasAuthenticMarkers = lowerText.Contains("transfer details") || lowerText.Contains("debited from");
                bool hasSyntheticMarkers = (lowerText.Contains("amount paid") && lowerText.Contains("transaction type")) ||
                                           lowerText.Contains("powered by phonepe");

                if (hasSyntheticMarkers || !hasAuthenticMarkers)
                {
                    flags.Add("PhonePe layout fingerprint mismatch (synthetic/unofficial receipt template).");
                    penalty += 60;
                }
            }
            else if (detectedApp == "Google Pay")
            {
                bool hasAuthenticGpay = lowerText.Contains("upi transaction id") || lowerText.Contains("completed");
                if (!hasAuthenticGpay)
                {
                    flags.Add("Google Pay layout fingerprint mismatch.");
                    penalty += 45;
                }
            }
            else if (detectedApp == "Paytm")
            {
                bool hasAuthenticPaytm = lowerText.Contains("upi ref no") || lowerText.Contains("paid successfully");
                if (!hasAuthenticPaytm)
                {
                    flags.Add("Paytm layout fingerprint mismatch.");
                    penalty += 45;
                }
            }

            return penalty;
        }

        private static string ComputeSha256(byte[] data)
        {
            return Convert.ToHexString(SHA256.HashData(data));
        }

        private record VerifiedUtrRecord(string Utr, decimal Amount, string ImageHash, DateTime VerifiedAtUtc);
    }
}
