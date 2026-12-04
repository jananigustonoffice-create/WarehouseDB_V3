using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace StoresManagementSystem.Models
{
    [Table("ManualTransferDetail")]
    public class ManualTransferDetail
    {
        [Key]
        [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
        public int ManualTransferDetailId { get; set; }

        public int ManualTransferId { get; set; }

        [ForeignKey("ManualTransferId")]
        public ManualTransfer? ManualTransfer { get; set; }   // ← CHANGED: made nullable

        [StringLength(100)]
        public string PO { get; set; } = string.Empty;        // ← CHANGED: default empty

        [Required]
        [StringLength(100)]
        public string ItemCode { get; set; } = string.Empty;  // ← CHANGED: default empty

        [StringLength(500)]
        public string Description { get; set; } = string.Empty;

        [StringLength(50)]
        public string UOM { get; set; } = string.Empty;

        public decimal Qty { get; set; }

        public int NumberOfRolls { get; set; }

        public DateTime CreatedDate { get; set; } = DateTime.Now;
    }
}