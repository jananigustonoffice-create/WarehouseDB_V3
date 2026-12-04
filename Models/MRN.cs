using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace StoresManagementSystem.Models
{
    public class MRN
    {
        [Key]
        public int MRNId { get; set; }

        [Required]
        [StringLength(50)]
        [Display(Name = "MRN Number")]
        public string MRNNo { get; set; }

        [Required]
        [StringLength(50)]
        [Display(Name = "Factory Code")]
        public string FactoryCode { get; set; }

        [Required]
        [StringLength(50)]
        [Display(Name = "Buyer Code")]
        public string BuyerCode { get; set; }

        [Required]
        [StringLength(100)]
        [Display(Name = "Production Line")]
        public string ProductionLine { get; set; }

        [Display(Name = "MRN Date")]
        public DateTime MRNDate { get; set; }

        [StringLength(500)]
        [Display(Name = "Remarks")]
        public string Remarks { get; set; }

        public DateTime CreatedDate { get; set; }

        [StringLength(100)]
        public string CreatedBy { get; set; }

        public DateTime? ModifiedDate { get; set; }

        [StringLength(100)]
        public string ModifiedBy { get; set; }

        // Navigation properties
        public virtual Factory Factory { get; set; }
        public virtual Buyer Buyer { get; set; }

        // List of MRN details
        public virtual List<MRNDetails> MRNDetails { get; set; }
    }

    public class MRNDetails
    {
        [Key]
        public int DetailId { get; set; }

        public int MRNId { get; set; }

        [Required]
        [StringLength(50)]
        public string BuyerPO { get; set; }

        [StringLength(50)]
        public string Model { get; set; }

        [StringLength(50)]
        public string Colour { get; set; }

        [StringLength(50)]
        public string Version { get; set; }

        [StringLength(50)]
        public string ConsumptionDate { get; set; }

        [Required]
        [StringLength(50)]
        public string ItemCode { get; set; }

        [StringLength(1000)]
        public string ItemName { get; set; }

        [StringLength(1000)]
        public string Quality { get; set; }

        [StringLength(50)]
        public string Color { get; set; }

        [StringLength(50)]
        public string MakerConsumption { get; set; }

        public int OrderQty { get; set; }

        public decimal TotalRequest { get; set; }

        public decimal CurrentReceived { get; set; }

        public decimal BalanceReceived { get; set; }

        public decimal RequestLength { get; set; }

        [StringLength(50)]
        public string MakerRefNo { get; set; }

        [StringLength(50)]
        public string Width { get; set; }

        [StringLength(50)]
        public string Length { get; set; }

        // Navigation properties
        [ForeignKey("MRNId")]
        public virtual MRN MRN { get; set; }
    }
}