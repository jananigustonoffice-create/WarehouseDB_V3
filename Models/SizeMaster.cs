using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace StoresManagementSystem.Models
{
    [Table("SizeMasters")]
    public class SizeMaster
    {
        [Key]
        [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
        public int SizeID { get; set; }

        [Required(ErrorMessage = "Size Code is required")]
        [StringLength(50, ErrorMessage = "Size Code cannot exceed 50 characters")]
        [Display(Name = "Size Code")]
        public string SizeCode { get; set; }

        [Required(ErrorMessage = "Description is required")]
        [StringLength(255, ErrorMessage = "Description cannot exceed 255 characters")]
        [Display(Name = "Description")]
        public string? Description { get; set; }

        [Required(ErrorMessage = "Category is required")]
        [StringLength(20, ErrorMessage = "Category Code cannot exceed 20 characters")]
        [Display(Name = "Category")]
        public string CategoryCode { get; set; }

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

        [ForeignKey("CategoryCode")]
        public virtual Category? Category { get; set; }
    }
}