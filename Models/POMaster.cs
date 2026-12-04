namespace StoresManagementSystem.Models
{
    public class POMaster
    {
        public POMaster()
        {
            PODetails = new HashSet<PODetail>();
        }

        public int Id { get; set; }
        public string Buyer { get; set; }
        public string BuyerPO { get; set; }
        public string Style { get; set; }
        public string Color { get; set; }
        public DateTime DeliveryDate { get; set; }
        public DateTime CreatedDate { get; set; }
        public string CreatedBy { get; set; }

        // Plani8 order template columns (all optional - older uploads leave them null)
        public string? TypeOfOrder { get; set; }
        public string? Season { get; set; }
        public string? ProductType { get; set; }
        public decimal? SMV { get; set; }
        public string? OCSNo { get; set; }
        public decimal? TolerancePercent { get; set; }
        public string? ShipmentMode { get; set; }
        public string? Destination { get; set; }
        public DateTime? OrderDate { get; set; }

        // Navigation property
        public virtual ICollection<PODetail> PODetails { get; set; }
    }
}