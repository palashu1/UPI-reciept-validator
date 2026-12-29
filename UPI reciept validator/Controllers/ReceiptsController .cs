using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using UPI_reciept_validator.DTO;
using UPI_reciept_validator.Services;

namespace UPI_reciept_validator.Controllers
{
    [ApiController]
    [Route("api/v1/[controller]")]
    public class ReceiptsController : ControllerBase
    {
        private readonly IReceiptVerificationService _verificationService;

        public ReceiptsController(IReceiptVerificationService verificationService)
        {
            _verificationService = verificationService;
        }

        [HttpPost("verify")]
        [Consumes("multipart/form-data")]
        [ProducesResponseType(typeof(VerifyReceiptResponseDto), StatusCodes.Status200OK)]
        [ProducesResponseType(StatusCodes.Status400BadRequest)]
        public async Task<IActionResult> VerifyReceipt([FromForm] VerifyReceiptRequestDto request)
        {
            if (request.ReceiptImage == null || request.ReceiptImage.Length == 0)
                return BadRequest(new { message = "Please upload a valid receipt image." });

            var allowedExtensions = new[] { ".jpg", ".jpeg", ".png", ".webp" };
            var extension = Path.GetExtension(request.ReceiptImage.FileName).ToLowerInvariant();
            if (!allowedExtensions.Contains(extension))
                return BadRequest(new { message = "Only JPG, PNG, or WEBP images are supported." });

            var result = await _verificationService.VerifyReceiptAsync(request);
            return Ok(result);
        }
    }
}
