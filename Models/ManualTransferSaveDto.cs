using System;
using System.Collections.Generic;

namespace StoresManagementSystem.Models
{
    public class ManualTransferSaveDto
    {
        public string ManualTransferNo { get; set; }
        public string FromFactoryCode { get; set; }
        public string ToFactoryCode { get; set; }
        public string Address { get; set; }
        public DateTime TransferDate { get; set; }
        public string VehicleNo { get; set; }
        public string RecipientName { get; set; }
        public string PreparedBy { get; set; }
        public string AuthorizedBy { get; set; }
        public List<ManualTransferDetailDto> Details { get; set; }
    }

    public class ManualTransferDetailDto
    {
        public string PO { get; set; }
        public string ItemCode { get; set; }
        public string Description { get; set; }
        public string UOM { get; set; }
        public decimal Qty { get; set; }
        public int NumberOfRolls { get; set; }
    }
}