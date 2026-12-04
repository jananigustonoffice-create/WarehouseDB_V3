// Models/PasswordResetRequest.cs
using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace StoresManagementSystem.Models
{
    [Table("PasswordResetRequests", Schema = "dbo")]
    public class PasswordResetRequest
    {
        [Key]
        [Column("Id")]
        public int Id { get; set; }

        [Required]
        [StringLength(50)]
        [Column("UserId")]
        public string UserId { get; set; }

        [Required]
        [StringLength(20)]
        [Column("FactoryCode")]
        public string FactoryCode { get; set; }

        [StringLength(50)]
        [Column("DepartmentName")]
        public string? DepartmentName { get; set; }

        [Column("RequestedDate")]
        public DateTime RequestedDate { get; set; } = DateTime.Now;

        // Pending, Completed, Rejected
        [Required]
        [StringLength(20)]
        [Column("Status")]
        public string Status { get; set; } = "Pending";

        [StringLength(50)]
        [Column("ProcessedBy")]
        public string? ProcessedBy { get; set; }

        [Column("ProcessedDate")]
        public DateTime? ProcessedDate { get; set; }
    }
}
