using System.ComponentModel.DataAnnotations;

namespace PiscinerosAPI.Models
{
    public class PasswordResetCode
    {
        public int Id { get; set; }

        [Required]
        [MaxLength(450)]
        public string UserId { get; set; } = string.Empty;

        [Required]
        [MaxLength(64)]
        public string CodeHash { get; set; } = string.Empty;

        public DateTime ExpiresAtUtc { get; set; }

        public int Attempts { get; set; } = 0;

        public bool Used { get; set; } = false;

        public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    }
}
