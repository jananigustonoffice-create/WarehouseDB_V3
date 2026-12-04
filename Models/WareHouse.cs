using Microsoft.AspNetCore.Mvc.ModelBinding.Validation;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace StoresManagementSystem.Models
{
    public class WareHouse
    {
        [Key]
        [Required]
        [StringLength(50)]
        public string WareHouseCode { get; set; }

        [Required]
        [StringLength(50)]
        public string FactoryCode { get; set; }

        [Required]
        [StringLength(150)]
        public string WareHouseName { get; set; }

        public DateTime LastUpdated { get; set; } = DateTime.Now;

        [ForeignKey("FactoryCode")]
        [ValidateNever]
        public virtual Factory Factory { get; set; }

        // ---------- Audit ----------
        [StringLength(100)]
        public string? CreatedBy { get; set; }
        public DateTime? CreatedOn { get; set; }

        [StringLength(100)]
        public string? ModifiedBy { get; set; }

        [StringLength(100)]
        public string? DeletedBy { get; set; }
        public DateTime? DeletedOn { get; set; }

        public bool IsDeleted { get; set; }
    }
}