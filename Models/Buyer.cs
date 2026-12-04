using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace StoresManagementSystem.Models
{
    [Table("Buyer", Schema = "dbo")]
    public class Buyer
    {
        [Key]
        [Required]
        [StringLength(50)]
        [Column("BCode")]
        public string BCode { get; set; }

        [Required]
        [StringLength(50)]
        [Column("BType")]
        public string BType { get; set; }

        [Required]
        [StringLength(100)]
        [Column("BName")]
        public string BName { get; set; }

        public DateTime? LastUpdated { get; set; }

        // ---------- Audit ----------
        [StringLength(100)]
        public string? CreatedBy { get; set; }      // username who SAVED it
        public DateTime? CreatedOn { get; set; }

        [StringLength(100)]
        public string? ModifiedBy { get; set; }     // username who last EDITED it

        [StringLength(100)]
        public string? DeletedBy { get; set; }      // username who DELETED it
        public DateTime? DeletedOn { get; set; }

        public bool IsDeleted { get; set; }
    }
}