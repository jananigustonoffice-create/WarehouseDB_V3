using Microsoft.AspNetCore.Mvc.ModelBinding.Validation;
using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace StoresManagementSystem.Models
{
    public class Location
    {
        [Key]
        public int LocationID { get; set; }

        [Required(ErrorMessage = "Please select a factory")]
        [Display(Name = "Factory")]
        [ForeignKey("Factory")]
        public string FactoryCode { get; set; }

        [Required(ErrorMessage = "Please select a warehouse")]
        [Display(Name = "Warehouse")]
        [ForeignKey("WareHouse")]
        public string WareHouseCode { get; set; }

        // Must match the real nvarchar(100) column, not just today's longest
        // value - EF Core sizes the OPENJSON extraction column used to
        // translate List<string>.Contains(l.SequenceNumber) queries from this
        // annotation, so a too-short length here silently truncates the
        // compared value (e.g. "L00463" -> "L0046") and the IN-clause lookup
        // then matches nothing, even though a plain "==" comparison is fine.
        [StringLength(100)]
        [Display(Name = "Sequence Number")]
        public string SequenceNumber { get; set; }

        [StringLength(50)]
        public string? RackName { get; set; }

        [StringLength(50)]
        public string? ShellName { get; set; }

        [StringLength(50)]
        public string? BinName { get; set; }

        public bool ActiveStatus { get; set; } = true;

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

        [ValidateNever]
        public virtual Factory Factory { get; set; }

        [ValidateNever]
        public virtual WareHouse WareHouse { get; set; }

        public bool HasAtLeastOneLocationField()
        {
            return !string.IsNullOrWhiteSpace(RackName) ||
                   !string.IsNullOrWhiteSpace(ShellName) ||
                   !string.IsNullOrWhiteSpace(BinName);
        }
    }
}