using System;
using System.ComponentModel.DataAnnotations;

namespace StoresManagementSystem.Models
{
    public class Factory
    {
        [Key]
        [Required]
        [StringLength(5, ErrorMessage = "Factory Code cannot exceed 5 characters")]
        [RegularExpression(@"^[A-Za-z]+$", ErrorMessage = "Factory Code must contain letters only (no numbers or symbols).")]
        public string FactoryCode { get; set; }

        [Required]
        [StringLength(50)]
        public string FactoryName { get; set; }

        [StringLength(250)]
        public string? Address { get; set; }

        [StringLength(50)]
        public string? Telephone { get; set; }

        [StringLength(100)]
        [EmailAddress(ErrorMessage = "Enter a valid email address.")]
        public string? Email { get; set; }

        public int? NumberOfSubWarehouses { get; set; }

        public DateTime LastUpdated { get; set; }

        // ---------- Audit ----------
        [StringLength(100)]
        public string? CreatedBy { get; set; }      // username who SAVED it
        public DateTime? CreatedOn { get; set; }

        [StringLength(100)]
        public string? ModifiedBy { get; set; }     // username who last EDITED it

        [StringLength(100)]
        public string? DeletedBy { get; set; }      // username who DELETED it
        public DateTime? DeletedOn { get; set; }

        public bool IsDeleted { get; set; }
    }
}