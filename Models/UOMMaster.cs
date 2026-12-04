using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace StoresManagementSystem.Models
{
    [Table("UOMMasters")]
    public class UOMMaster
    {
        [Key]
        [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
        [Display(Name = "UOM Id")]
        public int UOMId { get; set; }

        [Required(ErrorMessage = "UOM Code is required")]
        [StringLength(20, ErrorMessage = "UOM Code cannot exceed 20 characters")]
        [Display(Name = "UOM Code")]
        public string UOMCode { get; set; }

        [Required(ErrorMessage = "UOM Name is required")]
        [StringLength(100, ErrorMessage = "UOM Name cannot exceed 100 characters")]
        [Display(Name = "UOM Name")]
        public string UOMName { get; set; }

        [Required(ErrorMessage = "Active status is required")]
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