using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Threading.Tasks;

namespace StoresManagementSystem.Models
{
    public class MRNItemDto
    {
        public string ItemCode { get; set; }
        public string ItemName { get; set; }
        public string Quality { get; set; }
        public string Color { get; set; }
        public string MakerConsumption { get; set; }
        public int OrderQty { get; set; }
        public decimal TotalRequest { get; set; }
        public decimal CurrentReceived { get; set; }
        public decimal BalanceReceived { get; set; }
        public decimal RequestLength { get; set; }
        public string MakerRefNo { get; set; }
        public string Width { get; set; }
        public string Length { get; set; }
        public string Model { get; set; }
        public string Colour { get; set; }
        public string Version { get; set; }
        public string ConsumptionDate { get; set; }
        public string BuyerPO { get; set; }
    }
}