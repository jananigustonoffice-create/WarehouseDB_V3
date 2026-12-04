using System;
using System.ComponentModel.DataAnnotations;

namespace StoresManagementSystem.Models
{
    public class InventoryStatusViewModel
    {
        // Main model for the view
    }

    public class ItemCodeSuggestion
    {
        public string ItemCode { get; set; } = string.Empty;
        public string ItemName { get; set; } = string.Empty;
        public string Quality { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty; // NEW
    }

    public class InventoryStatusDetail
    {
        public string ItemCode { get; set; } = "-";
        public string ItemName { get; set; } = "-";
        public string Description { get; set; } = "-";
        public string FactoryCode { get; set; } = "-";
        public string RackName { get; set; } = "-";
        public string ShellName { get; set; } = "-";
        public string BinName { get; set; } = "-";
        public string PONumber { get; set; } = "-";
        public string InvoiceNumber { get; set; } = "-";
        public decimal QtyMTS { get; set; }
        public decimal IssueQty { get; set; }
        public decimal ReturnQty { get; set; }
        public decimal BalanceQty => QtyMTS - IssueQty + ReturnQty;
        public string RollNumber { get; set; } = "-";
        public string Supplier { get; set; } = "-";
        public string Status { get; set; } = "-";
        public string SequenceNumber { get; set; } = "";

        // A split-off child roll's barcode is "<parent>-1", "<parent>-2", ... and
        // its Status is "Split". It holds real stock (the split moved that qty off
        // the parent), so it counts in every qty total - it's only left out of
        // the record count, which counts rolls as received.
        public bool IsSplitChild =>
            (!string.IsNullOrEmpty(SequenceNumber) && SequenceNumber.Contains('-'))
            || string.Equals(Status, "Split", System.StringComparison.OrdinalIgnoreCase);

        // A parent roll whose whole qty went onto split rolls (QtyMTS 0) - nothing
        // left on it, so it's hidden from the detail lists.
        public bool IsClosedBySplit => QtyMTS <= 0 && IssueQty <= 0;
    }
}