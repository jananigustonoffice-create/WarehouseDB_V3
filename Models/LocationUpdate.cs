using System.ComponentModel.DataAnnotations;

namespace StoresManagementSystem.Models
{
    // Stores a history record every time an already-stored item's
    // location is moved to a new location.
    public class LocationUpdate
    {
        [Key]
        public int Id { get; set; }

        [StringLength(100)]
        public string? ReferenceNumber { get; set; }

        [StringLength(50)]
        public string? OldLocation { get; set; }

        [StringLength(50)]
        public string? NewLocation { get; set; }

        public DateTime? UpdatedAt { get; set; }

        [StringLength(100)]
        public string? UpdatedBy { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.Now;
    }

    // ===== Request DTOs used by LocationUpdateController =====

    public class LocationUpdateRequest
    {
        public int RollCount { get; set; }
        public List<LocationUpdatePair> LocationRefNoPairs { get; set; } = new();
    }

    public class LocationUpdatePair
    {
        public string Location { get; set; }
        public string ReferenceNumber { get; set; }
    }
}