using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Collections.Generic;
using System.Linq;

namespace StoresManagementSystem.Models
{
    [Table("StyleMasters")]
    public class StyleMaster
    {
        [Key]
        public int Id { get; set; }

        [Required]
        [StringLength(50)]
        [Column("Model")]
        public string Model { get; set; }

        [Required]
        [StringLength(500)]
        [Column("ItemCode")]
        public string ItemCode { get; set; }

        [Required]
        [StringLength(50)]
        [Column("BuyerCode")]
        public string BuyerCode { get; set; }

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

        // Navigation properties
        [ForeignKey("BuyerCode")]
        public virtual Buyer? Buyer { get; set; }

        // Helper property to get/set ItemCodes as list
        [NotMapped]
        public List<string> ItemCodeList
        {
            get => string.IsNullOrEmpty(ItemCode) ? new List<string>() : ItemCode.Split(',').Select(i => i.Trim()).ToList();
            set => ItemCode = value != null && value.Any() ? string.Join(",", value) : null;
        }
    }
}