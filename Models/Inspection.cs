namespace StoresManagementSystem.Models
{
    public class Inspection
    {
        public string SelectedInvoiceNumber { get; set; }
        public string SelectedLotNo { get; set; }
        public List<string> InvoiceNumbers { get; set; } = new List<string>();
        public List<string> LotNos { get; set; } = new List<string>();
    }
}
