using System.ComponentModel.DataAnnotations;

namespace StoresManagementSystem.Models
{
    public class Unloading
    {
        [Key]
        public int Id { get; set; }

        [StringLength(50)]
        public string? Location { get; set; }

        [StringLength(100)]
        public string? ReferenceNumber { get; set; }

        [StringLength(50)]
        public string? RollStatus { get; set; }

        public DateTime? ScannedAt { get; set; }

        [StringLength(500)]
        public string? Comment { get; set; }

        public bool IsStored { get; set; }
        public bool IsSelected { get; set; } = false; 
        public DateTime CreatedAt { get; set; } = DateTime.Now;

        [StringLength(100)]
        public string? CreatedBy { get; set; }

        [StringLength(100)]
        public string? ModifiedBy { get; set; }     // username who last touched this row
    }
}