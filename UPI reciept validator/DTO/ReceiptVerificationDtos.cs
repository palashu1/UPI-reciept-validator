using System.ComponentModel.DataAnnotations;

namespace UPI_reciept_validator.DTO
{
    public class VerifyReceiptRequestDto
    {
        [Required(ErrorMessage = "Receipt image is required.")]
        public IFormFile ReceiptImage { get; set; } = default!;

        // Optional: Agar shopkeeper expected amount daalna chahe cross-check ke liye
        public decimal? ExpectedAmount { get; set; }
    }

    public class VerifyReceiptResponseDto
    {
        public string Status { get; set; } = "UNKNOWN"; // VERIFIED, SUSPICIOUS, FAKE
        public int RiskScore { get; set; } // 0 (Safe) to 100 (Confirmed Fake)
        public ExtractedReceiptDataDto ExtractedData { get; set; } = new();
        public List<string> Flags { get; set; } = new();
        public DateTime VerifiedAtUtc { get; set; } = DateTime.UtcNow;
    }

    public class ExtractedReceiptDataDto
    {
        public string? DetectedApp { get; set; }
        public string? UtrNumber { get; set; }
        public decimal? Amount { get; set; }
        public string? RawTextSnippet { get; set; }
    }
}
