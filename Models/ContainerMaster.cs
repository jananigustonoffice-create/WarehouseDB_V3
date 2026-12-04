using System;
using System.ComponentModel.DataAnnotations;

namespace StoresManagementSystem.Models
{
    public class ContainerMaster
    {
        public int ContainerId { get; set; }

        [Required(ErrorMessage = "Container Type is required")]
        [MaxLength(50, ErrorMessage = "Container Type cannot exceed 50 characters")]
        [Display(Name = "Container Type")]
        public string ContainerType { get; set; }

        [MaxLength(55, ErrorMessage = "Barcode Prefix cannot exceed 55 characters")]
        [Display(Name = "Barcode Prefix")]
        public string BarcodePrefix { get; set; }

        [Display(Name = "Is Active")]
        public bool IsActive { get; set; } = true;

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