using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Collections.Generic;

namespace StoresManagementSystem.Models
{
    public class Issuing
    {
        [Key]
        public int Id { get; set; }

        [Required]
        [StringLength(50)]
        [Display(Name = "Transaction Order ID")]
        public string TransactionOrderId { get; set; }

        [Required]
        [StringLength(50)]
        [Display(Name = "From Factory")]
        public string FromFactoryCode { get; set; }

        [StringLength(50)]
        [Display(Name = "To Factory")]
        public string? ToFactoryCode { get; set; }

        [Required]
        [StringLength(50)]
        [Display(Name = "To Warehouse")]
        public string ToWarehouseCode { get; set; }

        [Required]
        [Display(Name = "Transaction Date")]
        [DataType(DataType.DateTime)]
        public DateTime TransactionDate { get; set; }

        [StringLength(500)]
        public string? Remarks { get; set; }

        [StringLength(100)]
        public string? CreatedBy { get; set; }

        [DataType(DataType.DateTime)]
        public DateTime CreatedDate { get; set; }

        // Navigation properties
        [ForeignKey("FromFactoryCode")]
        public virtual Factory FromFactory { get; set; }

        // Update navigation property to allow NULL
        [ForeignKey("ToFactoryCode")]
        public virtual Factory? ToFactory { get; set; }

        [ForeignKey("ToWarehouseCode")]
        public virtual WareHouse ToWarehouse { get; set; }

        // Add navigation property for IssuingDetails
        public virtual ICollection<IssuingDetail> IssuingDetails { get; set; }
    }
}