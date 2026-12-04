using System.Collections.Generic;

namespace StoresManagementSystem.Models
{
    public class InvoiceSummary
    {
        public Invoice Invoice { get; set; }
        public List<InvoiceItem> InvoiceItems { get; set; }
        public int TotalItems { get; set; }
        public int PassCount { get; set; }
        public int FailCount { get; set; }
        public decimal TotalQuantity { get; set; }
        public decimal TotalWeight { get; set; }
    }

    public class InvoiceSearchModel
    {
        public string InvoiceNumber { get; set; }
    }
}