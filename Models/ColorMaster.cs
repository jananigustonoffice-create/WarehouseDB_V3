using System;
using System.ComponentModel.DataAnnotations;

namespace StoresManagementSystem.Models
{
    public class ColorMaster
    {
        public int ColorId { get; set; }

        [Required(ErrorMessage = "Color Code is required")]
        [MaxLength(20, ErrorMessage = "Color Code cannot exceed 20 characters")]
        [Display(Name = "Color Code")]
        public string ColorCode { get; set; }

        [Required(ErrorMessage = "Color Name is required")]
        [MaxLength(100, ErrorMessage = "Color Name cannot exceed 100 characters")]
        [Display(Name = "Color Name")]
        public string ColorName { get; set; }

        [MaxLength(20, ErrorMessage = "Short Name cannot exceed 20 characters")]
        [Display(Name = "Short Name")]
        public string? ShortName { get; set; }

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