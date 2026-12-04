using System;
using System.ComponentModel.DataAnnotations;

namespace StoresManagementSystem.Models
{
    public class Supplier
    {
        [Key] // Primary Key
        [Required]
        [StringLength(50)]
        public string SCode { get; set; }

        [Required]
        [StringLength(50)]
        public string SName { get; set; }

        public DateTime? LastUpdated { get; set; }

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
