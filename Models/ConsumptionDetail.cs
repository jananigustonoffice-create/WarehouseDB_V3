using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace StoresManagementSystem.Models
{
    public class ConsumptionDetail
    {
        [Key]
        public int ConDetailId { get; set; }

        [Required]
        public int ConId { get; set; }

        [Required]
        [StringLength(50)]
        [Display(Name = "Item Code")]
        public string ItemCode { get; set; }

        [Required]
        [StringLength(100)]
        [Display(Name = "Maker Consumption")]
        public string MakerConsumption { get; set; }

        // Navigation property back to master
        [ForeignKey("ConId")]
        public virtual ConsumptionMaster ConsumptionMaster { get; set; }
    }
}