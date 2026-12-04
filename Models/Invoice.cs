using Microsoft.AspNetCore.Mvc.ModelBinding.Validation;
using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace StoresManagementSystem.Models
{
    public class Invoice
    {
        [Key]
        public int InvoiceID { get; set; }

        [Required]
        [StringLength(50)]
        public string InvoiceNumber { get; set; } = string.Empty;

        [Required]
        public string SCode { get; set; } = string.Empty;

        [Required]
        public string FactoryCode { get; set; } = string.Empty;
        public string BCode { get; set; } = string.Empty;

        [Required]
        public DateTime InvoiceDate { get; set; }

        public string StoresArea { get; set; } = "Main";
        public string UOM { get; set; } = string.Empty;
        public string IMPNo { get; set; } = string.Empty;
        public string CUSDECNo { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; } = DateTime.Now;
        public DateTime? UpdatedAt { get; set; }

        [StringLength(100)]
        public string? CreatedBy { get; set; }      // username who SAVED it

        [StringLength(100)]
        public string? ModifiedBy { get; set; }     // username who last EDITED it

        // Navigation properties
        [ForeignKey("SCode")]
        [ValidateNever]
        public virtual Supplier Supplier { get; set; }

        [ForeignKey("FactoryCode")]
        [ValidateNever]
        public virtual Factory Factory { get; set; }

        [ForeignKey("BCode")]
        [ValidateNever]
        public virtual Buyer Buyer { get; set; }

        [ValidateNever]
        public virtual ICollection<InvoiceItem> InvoiceItems { get; set; } = new List<InvoiceItem>();
    }

    public class InvoiceItem
    {
        [Key]
        public int InvoiceItemID { get; set; }

        [Required]
        public int InvoiceID { get; set; }

        [Required]
        public int ItemID { get; set; }

        [NotMapped]
        public string ItemCode { get; set; } = string.Empty;
        public string PONumber { get; set; } = string.Empty;
        public string RollNumber { get; set; } = string.Empty;
        public string Quality { get; set; } = string.Empty;
        public string Colour { get; set; } = string.Empty;
        public string LotNo { get; set; } = string.Empty;

        public decimal? QtyMTS { get; set; }
        public decimal? CutWidth { get; set; }
        public int? GSM { get; set; }
        public decimal? NetWeightKG { get; set; }

        [StringLength(10)]
        public string SequenceNumber { get; set; } = string.Empty;

        public DateTime CreatedAt { get; set; } = DateTime.Now;
        public DateTime? UpdatedAt { get; set; }

        // Whether this row's barcode has been printed - used by the Split History
        // screen (Issuing > Split) to track print status for split child rolls.
        public bool Printed { get; set; } = false;
        public DateTime? PrintedOn { get; set; }

        [StringLength(100)]
        public string? PrintedBy { get; set; }

        [StringLength(50)]
        public string? Status { get; set; } = "Pending";

        [StringLength(50)]
        public string? LocationRefNo { get; set; } = string.Empty;

        [StringLength(500)]
        public string? Comment { get; set; } = string.Empty;

        [StringLength(50)]
        public string? PassQty { get; set; } = "0";

        [StringLength(50)]
        public string? RejectQty { get; set; } = "0";

        [StringLength(50)]
        public string? IssueQty { get; set; } = string.Empty;

        [StringLength(50)]
        public string? ReturnQty { get; set; } = string.Empty;

        public int? NoCount { get; set; } = 0;

        [StringLength(100)]
        public string? CreatedBy { get; set; }      // username who SAVED it

        [StringLength(100)]
        public string? ModifiedBy { get; set; }     // username who last EDITED it

        [ForeignKey("InvoiceID")]
        [ValidateNever]
        public virtual Invoice Invoice { get; set; }

        [ForeignKey("ItemID")]
        [ValidateNever]
        public virtual ItemMaster Item { get; set; }
    }

    // Model for combined form data
    public class CombinedInvoiceModel
    {
        public int InvoiceID { get; set; }
        public string InvoiceNumber { get; set; } = string.Empty;
        public string SCode { get; set; } = string.Empty;
        public string FactoryCode { get; set; } = string.Empty;
        public string BCode { get; set; } = string.Empty;
        public DateTime InvoiceDate { get; set; }
        public string StoresArea { get; set; } = "Main";
        public string UOM { get; set; } = string.Empty;
        public string IMPNo { get; set; } = string.Empty;
        public string CUSDECNo { get; set; } = string.Empty;

        public int InvoiceItemID { get; set; }
        public string PONumber { get; set; } = string.Empty;
        public string ItemCode { get; set; } = string.Empty;
        public string Quality { get; set; } = string.Empty;
        public string Colour { get; set; } = string.Empty;
        public string RollData { get; set; } = string.Empty;
        public string SequenceNumber { get; set; } = string.Empty;
        // Edit Invoice: comma-separated InvoiceItemIDs of rolls removed in the grid
        public string DeletedItemIds { get; set; } = string.Empty;

        public string Status { get; set; } = string.Empty;
        public string Comment { get; set; } = string.Empty;

        public string PassQty { get; set; } = string.Empty;
        public string RejectQty { get; set; } = string.Empty;
        public string IssueQty { get; set; } = string.Empty;
        public string ReturnQty { get; set; } = string.Empty;
        public int? NoCount { get; set; } = 0;

        public string ItemType { get; set; } = "Fabric";
        public string FabricPONumber { get; set; } = string.Empty;
        public string FabricQuality { get; set; } = string.Empty;
        public string FabricColour { get; set; } = string.Empty;
        public string FabricItemCode { get; set; } = string.Empty;
        public string AccessoriesPONumber { get; set; } = string.Empty;
        public string AccessoriesQuality { get; set; } = string.Empty;
        public string AccessoriesColour { get; set; } = string.Empty;
        public string AccessoriesItemCode { get; set; } = string.Empty;
        public string ThreadPONumber { get; set; } = string.Empty;
        public string ThreadQuality { get; set; } = string.Empty;
        public string ThreadColour { get; set; } = string.Empty;
        public string ThreadItemCode { get; set; } = string.Empty;
    }

    public class RollData
    {
        // Set only by "Edit Invoice" (edit all rolls at once); 0 for new rolls.
        public int InvoiceItemID { get; set; }
        public string RollNumber { get; set; } = string.Empty;
        public string LotNo { get; set; } = string.Empty;
        public string PONumber { get; set; } = string.Empty;
        public string Quality { get; set; } = string.Empty;
        public string Colour { get; set; } = string.Empty;
        public string ItemCode { get; set; } = string.Empty;
        public decimal? QtyMTS { get; set; }
        public decimal? CutWidth { get; set; }
        public int? GSM { get; set; }
        public decimal? NetWeightKG { get; set; }
    }
}
