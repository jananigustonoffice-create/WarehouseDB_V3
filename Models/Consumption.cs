using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace StoresManagementSystem.Models
{
    public class Consumption
    {
        public string BuyerPO { get; set; }
        public string Style { get; set; }
        public string Color { get; set; }
        public string Version { get; set; }
        public DateTime Date { get; set; } = DateTime.Now;

        // Existing fields
        public string ItemCode { get; set; }
        public string ItemName { get; set; }

        // New fields
        public string UOM { get; set; }
        public string MakerConsumption { get; set; }
    }
}