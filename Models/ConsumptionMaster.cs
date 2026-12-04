using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace StoresManagementSystem.Models
{
    public class ConsumptionMaster
    {
        [Key]
        public int ConId { get; set; }

        [Required]
        [StringLength(50)]
        [Display(Name = "Buyer PO")]
        public string BuyerPO { get; set; }

        [Required]
        [StringLength(50)]
        [Display(Name = "Model")]
        public string Model { get; set; }

        [Required]
        [StringLength(50)]
        [Display(Name = "Colour")]
        public string Colour { get; set; }

        [Required]
        [StringLength(50)]
        public string Version { get; set; }

        [Required]
        [Display(Name = "Date")]
        public DateTime Date { get; set; }

        [StringLength(100)]
        public string CreatedBy { get; set; }

        public DateTime CreatedDate { get; set; } = DateTime.Now;

        [StringLength(100)]
        public string ModifiedBy { get; set; }

        public DateTime? ModifiedDate { get; set; }

        // Navigation property for details
        public virtual ICollection<ConsumptionDetail> ConsumptionDetails { get; set; }
    }
}