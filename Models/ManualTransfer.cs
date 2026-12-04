using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace StoresManagementSystem.Models
{
    [Table("ManualTransfer")]
    public class ManualTransfer
    {
        [Key]
        [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
        public int ManualTransferId { get; set; }

        [Required]
        [StringLength(50)]
        public string ManualTransferNo { get; set; } = string.Empty;

        [Required]
        [StringLength(50)]
        public string FromFactoryCode { get; set; } = string.Empty;

        [Required]
        [StringLength(50)]
        public string ToFactoryCode { get; set; } = string.Empty;

        [StringLength(500)]
        public string Address { get; set; } = string.Empty;    

        [Required]
        public DateTime TransferDate { get; set; }

        [StringLength(50)]
        public string VehicleNo { get; set; } = string.Empty;  

        public decimal TotalQty { get; set; }

        public int TotalRolls { get; set; }

        [StringLength(200)]
        public string RecipientName { get; set; } = string.Empty;  
        [StringLength(200)]
        public string PreparedBy { get; set; } = string.Empty;     

        [StringLength(200)]
        public string AuthorizedBy { get; set; } = string.Empty;   
        public DateTime CreatedDate { get; set; } = DateTime.Now;

        [StringLength(100)]
        public string CreatedBy { get; set; } = string.Empty;      

        public bool ActiveStatus { get; set; } = true;

        public List<ManualTransferDetail> Details { get; set; } = new List<ManualTransferDetail>();
    }
}