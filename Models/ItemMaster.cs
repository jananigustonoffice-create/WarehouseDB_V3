using Microsoft.AspNetCore.Mvc.ModelBinding.Validation;
using System;
using System.ComponentModel.DataAnnotations;

namespace StoresManagementSystem.Models
{
    public class ItemMaster
    {
        [Key]
        public int? ItemID { get; set; }

        [Required, StringLength(50)]
        public string ItemCode { get; set; }

        [Required, StringLength(200)]
        public string ItemName { get; set; }

        [Required, Display(Name = "Category")]
        public int CategoryID { get; set; }

        [Required, Display(Name = "SubCategory")]
        public int SubCategoryID { get; set; }

        [Required, StringLength(20)]
        public string ItemType { get; set; } = "Fabric";

        [Required, StringLength(50)]
        public string UOM { get; set; }

        [Required, StringLength(50)]
        public string SecondaryUOM { get; set; } = "M";

        [StringLength(100)]
        public string? Quality { get; set; }

        [StringLength(100)]
        public string? Color { get; set; }

        [StringLength(255)]
        public string Description { get; set; }

        public bool ActiveStatus { get; set; } = true;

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

        [ValidateNever]
        public virtual Category Category { get; set; }

        [ValidateNever]
        public virtual SubCategory SubCategory { get; set; }
    }
}