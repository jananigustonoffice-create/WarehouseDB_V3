using System;
using System.ComponentModel.DataAnnotations;

namespace StoresManagementSystem.Models
{
    public class InvoiceViewModel
    {
        public int InvoiceID { get; set; }

        [Required]
        public string InvoiceNumber { get; set; } = string.Empty;

        public DateTime InvoiceDate { get; set; }

        public string Supplier { get; set; } = string.Empty;

        public string Factory { get; set; } = string.Empty;

        public string Buyer { get; set; } = string.Empty;

        public decimal TotalQuantity { get; set; }

        public string? CreatedBy { get; set; }
        public string? ModifiedBy { get; set; }
    }

    public class InvoiceDetailViewModel
    {
        public int InvoiceItemID { get; set; }
        public string PoNumber { get; set; } = string.Empty;
        public string Quality { get; set; } = string.Empty;
        public string Colour { get; set; } = string.Empty;
        public string RollNumber { get; set; } = string.Empty;
        public string LotNo { get; set; } = string.Empty;
        public decimal Quantity { get; set; }
        public string Uom { get; set; } = string.Empty;
        public decimal CutWidth { get; set; }
        public decimal NetWeightKG { get; set; }
        public int Gsm { get; set; }
        public string ItemCode { get; set; } = string.Empty;
        public string ItemName { get; set; } = string.Empty;
        public string SequenceNumber { get; set; } = string.Empty;
    }
}