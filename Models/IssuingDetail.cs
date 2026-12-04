using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace StoresManagementSystem.Models
{
    public class IssuingDetail
    {
        [Key]
        public int Id { get; set; }

        [Required]
        public int IssuingId { get; set; }

        [Required]
        [StringLength(50)]
        public string LocationBarcode { get; set; }

        [Required]
        [StringLength(50)]
        public string RollBarcode { get; set; }

        [Required]
        [StringLength(50)]
        public string ItemCode { get; set; }

        [StringLength(100)]
        public string ItemName { get; set; }

        [StringLength(50)]
        public string Quality { get; set; }

        [StringLength(50)]
        public string Colour { get; set; }

        [Required]
        public decimal Quantity { get; set; }

        [DataType(DataType.DateTime)]
        public DateTime CreatedDate { get; set; }

        [StringLength(100)]
        public string CreatedBy { get; set; }

        // Navigation properties
        [ForeignKey("IssuingId")]
        public virtual Issuing Issuing { get; set; }
    }
}