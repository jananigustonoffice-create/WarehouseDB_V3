using Microsoft.AspNetCore.Mvc.Rendering;
using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace StoresManagementSystem.Models
{
    // Database Entity: Header
    [Table("AccessoriesHeaders")]
    public class AccessoriesHeader
    {
        [Key]
        public int Id { get; set; }

        [Required]
        [StringLength(50)]
        public string InvoiceNumber { get; set; } = string.Empty;

        [Required]
        public DateTime InvoiceDate { get; set; }

        [Required]
        [StringLength(50)]
        public string SupplierCode { get; set; } = string.Empty;

        [Required]
        [StringLength(50)]
        public string FactoryCode { get; set; } = string.Empty;

        [StringLength(50)]
        public string? BuyerCode { get; set; }

        [StringLength(50)]
        public string? ImpNo { get; set; }

        [StringLength(50)]
        public string? CusDecNo { get; set; }

        // ---------- Audit ----------
        [StringLength(100)]
        public string? CreatedBy { get; set; }      // username who SAVED it
        public DateTime? CreatedOn { get; set; }

        [StringLength(100)]
        public string? ModifiedBy { get; set; }     // username who last EDITED it
        public DateTime? LastUpdated { get; set; }

        public virtual List<AccessoriesDetail> Details { get; set; } = new List<AccessoriesDetail>();
    }

    // Database Entity: Details
    [Table("AccessoriesDetails")]
    public class AccessoriesDetail
    {
        [Key]
        public int Id { get; set; }

        public int HeaderId { get; set; }

        [ForeignKey("HeaderId")]
        public virtual AccessoriesHeader? Header { get; set; }

        [StringLength(50)]
        public string? PONumber { get; set; }

        [Required]
        [StringLength(50)]
        public string BatchNo { get; set; } = string.Empty;

        [Required]
        [StringLength(50)]
        public string ContainerNo { get; set; } = string.Empty;

        public int? ColorId { get; set; }

        [ForeignKey("ColorId")]
        public virtual ColorMaster? Color { get; set; }

        public int? SizeId { get; set; }

        [ForeignKey("SizeId")]
        public virtual SizeMaster? Size { get; set; }

        public int? ContainerId { get; set; }

        [ForeignKey("ContainerId")]
        public virtual ContainerMaster? ContainerType { get; set; }

        [Required]
        [StringLength(50)]
        public string ItemCode { get; set; } = string.Empty;

        [StringLength(200)]
        public string? ItemName { get; set; }

        [StringLength(50)]
        public string? UOM { get; set; }

        [Required]
        [Range(0.01, double.MaxValue, ErrorMessage = "Qty must be greater than 0")]
        public decimal Qty { get; set; }

        [Required]
        [StringLength(50)]
        [Display(Name = "Sequence Number")]
        public string SequenceNumber { get; set; } = string.Empty;

        // ===== Location / Qty tracking columns (already exist in the AccessoriesDetails table) =====

        [StringLength(50)]
        [Display(Name = "Location Ref No")]
        public string? LocationRefNo { get; set; }

        [StringLength(50)]
        [Display(Name = "Location Code")]
        public string? LocationCode { get; set; }

        // NOTE: these two are nvarchar(50) in the database, NOT decimal.
        [StringLength(50)]
        [Display(Name = "Updated Qty")]
        public string? UpdateQty { get; set; }

        [StringLength(50)]
        [Display(Name = "Issued Qty")]
        public string? IssuQty { get; set; }

        // How many child rows (barcodes) have been split off this row so far.
        // Mirrors InvoiceItem.NoCount for fabric - the next child barcode is
        // "{SequenceNumber}-{NoCount + 1}" (see IssuingController.ProcessSplitAccessories).
        public int? NoCount { get; set; } = 0;

        [StringLength(100)]
        public string? ModifiedBy { get; set; }     // username who last touched this row
        public DateTime? LastUpdated { get; set; }
    }

    // ViewModel for Index page (List + Dropdowns)
    public class AccessoriesIndexViewModel
    {
        public List<AccessoriesListViewModel> RecentInvoices { get; set; } = new List<AccessoriesListViewModel>();

        // Dropdown Lists
        public IEnumerable<SelectListItem> SupplierList { get; set; } = new List<SelectListItem>();
        public IEnumerable<SelectListItem> FactoryList { get; set; } = new List<SelectListItem>();
        public IEnumerable<SelectListItem> BuyerList { get; set; } = new List<SelectListItem>();
        public IEnumerable<SelectListItem> ColorList { get; set; } = new List<SelectListItem>();
        public IEnumerable<SelectListItem> SizeList { get; set; } = new List<SelectListItem>();
        public IEnumerable<SelectListItem> ContainerTypeList { get; set; } = new List<SelectListItem>();
        public IEnumerable<SelectListItem> ItemList { get; set; } = new List<SelectListItem>();
    }

    // List Item ViewModel
    public class AccessoriesListViewModel
    {
        public int Id { get; set; }
        public string? InvoiceNumber { get; set; }
        public DateTime InvoiceDate { get; set; }
        public string? SupplierCode { get; set; }
        public string? SupplierName { get; set; }
        public string? FactoryCode { get; set; }
        public string? FactoryName { get; set; }
        public string? BuyerCode { get; set; }
        public string? BuyerName { get; set; }
        public string? ImpNo { get; set; }
        public string? CusDecNo { get; set; }
        public int TotalItems { get; set; }
        public decimal TotalQuantity { get; set; }
        public string? CreatedBy { get; set; }
        public string? ModifiedBy { get; set; }
    }

    // ViewModel for the Form (Create/Edit)
    public class AccessoriesViewModel
    {
        public int Id { get; set; }  // 0 for new, >0 for edit

        // Header Properties
        [Required(ErrorMessage = "Invoice Number is required")]
        [Display(Name = "Invoice Number")]
        public string InvoiceNumber { get; set; } = string.Empty;

        [Required(ErrorMessage = "Invoice Date is required")]
        [Display(Name = "Invoice Date")]
        public DateTime InvoiceDate { get; set; } = DateTime.Today;

        [Required(ErrorMessage = "Supplier is required")]
        [Display(Name = "Supplier")]
        public string SupplierCode { get; set; } = string.Empty;

        [Required(ErrorMessage = "Factory is required")]
        [Display(Name = "Factory")]
        public string FactoryCode { get; set; } = string.Empty;

        [Display(Name = "Buyer")]
        public string? BuyerCode { get; set; }

        [Display(Name = "IMP No")]
        public string? ImpNo { get; set; }

        [Display(Name = "CUSDEC No")]
        public string? CusDecNo { get; set; }

        // Dropdown Lists
        public IEnumerable<SelectListItem> SupplierList { get; set; } = new List<SelectListItem>();
        public IEnumerable<SelectListItem> FactoryList { get; set; } = new List<SelectListItem>();
        public IEnumerable<SelectListItem> BuyerList { get; set; } = new List<SelectListItem>();
        public IEnumerable<SelectListItem> ColorList { get; set; } = new List<SelectListItem>();
        public IEnumerable<SelectListItem> SizeList { get; set; } = new List<SelectListItem>();
        public IEnumerable<SelectListItem> ContainerTypeList { get; set; } = new List<SelectListItem>();
        public IEnumerable<SelectListItem> ItemList { get; set; } = new List<SelectListItem>();

        // List of added details
        public List<AccessoriesDetailItem> Details { get; set; } = new List<AccessoriesDetailItem>();

        // Audit (read-only, populated when editing)
        public string? CreatedBy { get; set; }
        public DateTime? CreatedOn { get; set; }
        public string? ModifiedBy { get; set; }
        public DateTime? LastUpdated { get; set; }
    }

    // Detail Item for Form Submission
    public class AccessoriesDetailItem
    {
        public int Id { get; set; }  // For editing existing details

        // Display-only: the row's actual stored/printed barcode sequence number.
        // Populated when loading an existing row for edit; ignored on POST since
        // the server always keeps the existing row's real SequenceNumber.
        public string? SequenceNumber { get; set; }

        public string? PONumber { get; set; }

        [Required(ErrorMessage = "Batch No is required")]
        public string BatchNo { get; set; } = string.Empty;

        [Required(ErrorMessage = "Container No is required")]
        public string ContainerNo { get; set; } = string.Empty;

        public int? ColorId { get; set; }
        public int? SizeId { get; set; }
        public int? ContainerId { get; set; }

        [Required(ErrorMessage = "Item Code is required")]
        public string ItemCode { get; set; } = string.Empty;

        public string? ItemName { get; set; }
        public string? UOM { get; set; }

        [Required(ErrorMessage = "Quantity is required")]
        [Range(0.01, double.MaxValue, ErrorMessage = "Quantity must be greater than 0")]
        public decimal Qty { get; set; }

        // Display properties for edit
        public string? ColorName { get; set; }
        public string? SizeName { get; set; }
        public string? ContainerName { get; set; }
    }

    // Barcode ViewModel for printing
    public class AccessoriesBarcodeViewModel
    {
        public int Id { get; set; }
        public string? InvoiceNumber { get; set; }
        public string? InvoiceDate { get; set; }
        public string? SupplierCode { get; set; }
        public string? SupplierName { get; set; }
        public string? FactoryCode { get; set; }
        public string? FactoryName { get; set; }
        public string? BuyerCode { get; set; }
        public string? BuyerName { get; set; }
        public string? ImpNo { get; set; }
        public string? CusDecNo { get; set; }
        public List<AccessoriesDetailBarcodeItem> Items { get; set; } = new List<AccessoriesDetailBarcodeItem>();
    }

    // Barcode Detail Item
    public class AccessoriesDetailBarcodeItem
    {
        public int Id { get; set; }
        public int HeaderId { get; set; }
        public string? SequenceNumber { get; set; }
        public string? PONumber { get; set; }
        public string? BatchNo { get; set; }
        public string? ContainerNo { get; set; }
        public string? ColorName { get; set; }
        public string? SizeName { get; set; }
        public string? ContainerTypeName { get; set; }
        public string? ItemCode { get; set; }
        public string? ItemName { get; set; }
        public string? UOM { get; set; }
        public decimal Qty { get; set; }
    }

    // Database Entity: one row per "Split Accessories" action (Issuing > Split > Accessories).
    // Table is created on demand (see IssuingController.EnsureAccessorySplitHistoryTable) -
    // this app manages new tables that way rather than through EF migrations.
    [Table("AccessoriesSplitHistory")]
    public class AccessoriesSplitHistory
    {
        [Key]
        public int Id { get; set; }

        [Required]
        [StringLength(50)]
        public string ParentRNumber { get; set; } = string.Empty;

        [Required]
        [StringLength(50)]
        public string ChildRNumber { get; set; } = string.Empty;

        [StringLength(50)]
        public string? ItemCode { get; set; }

        [StringLength(200)]
        public string? ItemName { get; set; }

        [StringLength(100)]
        public string? ColorName { get; set; }

        [StringLength(50)]
        public string? SizeCode { get; set; }

        public decimal SplitQty { get; set; }
        public decimal RemainingQty { get; set; }

        [StringLength(100)]
        public string? SplitBy { get; set; }

        public DateTime SplitDate { get; set; } = DateTime.Now;

        // Whether this split's child barcode has been printed - shown/managed
        // from the Split History section on the Split screen.
        public bool Printed { get; set; } = false;
        public DateTime? PrintedOn { get; set; }

        [StringLength(100)]
        public string? PrintedBy { get; set; }

        // Header/invoice fields captured at split time so a damaged label can be
        // reprinted later from History with the exact same barcode layout used on
        // the Accessories invoice screen (see ProcessSplitAccessories).
        [StringLength(50)]
        public string? PONumber { get; set; }

        [StringLength(50)]
        public string? BatchNo { get; set; }

        [StringLength(50)]
        public string? ContainerNo { get; set; }

        [StringLength(20)]
        public string? UOM { get; set; }

        [StringLength(50)]
        public string? InvoiceNumber { get; set; }

        [StringLength(50)]
        public string? ImpNo { get; set; }

        [StringLength(20)]
        public string? InvoiceDate { get; set; }

        [StringLength(20)]
        public string? FactoryCode { get; set; }

        [StringLength(200)]
        public string? SupplierName { get; set; }

        [StringLength(200)]
        public string? BuyerName { get; set; }
    }

    // Database Entity: one returned accessory line (Module Management > Return >
    // Accessories). Returned stock can't be traced back to a barcode, so it's
    // recorded by Item Code only and added on top of the item's balance in
    // Inventory Status and Item Master. Table is created at startup (Program.cs).
    [Table("AccessoriesReturns")]
    public class AccessoriesReturn
    {
        [Key]
        public int Id { get; set; }

        [Required]
        [StringLength(30)]
        public string ReturnNo { get; set; } = string.Empty;

        // "Same" = returned within the user's own factory; "Inter" = returned
        // from another factory (FromFactoryCode) into the user's factory.
        [Required]
        [StringLength(10)]
        public string ReturnType { get; set; } = "Same";

        // Factory the stock is returned INTO (the logged-in user's factory).
        [Required]
        [StringLength(50)]
        public string FactoryCode { get; set; } = string.Empty;

        [StringLength(50)]
        public string? FromFactoryCode { get; set; }

        // Inter only: the scanned barcode (AccessoriesDetails.SequenceNumber) the
        // item code was taken from. For reference - stock still counts by Item Code.
        [StringLength(50)]
        public string? RefNo { get; set; }

        [Required]
        [StringLength(100)]
        public string ItemCode { get; set; } = string.Empty;

        [StringLength(500)]
        public string? ItemName { get; set; }

        [StringLength(50)]
        public string? UOM { get; set; }

        [Column(TypeName = "decimal(18,2)")]
        public decimal ReturnQty { get; set; }

        [StringLength(500)]
        public string? Remarks { get; set; }

        [StringLength(100)]
        public string? ReturnedBy { get; set; }

        public DateTime ReturnedOn { get; set; } = DateTime.Now;

        // Same Factory "new return barcode" mode: the barcode created for the
        // returned stock (its own AccessoriesDetails row, ACC<factory>R<7 digits>).
        // NULL = the return was added back onto RefNo itself.
        [StringLength(50)]
        public string? ReturnBarcode { get; set; }

        // Label print tracking for ReturnBarcode (reprint from Return History).
        public bool Printed { get; set; }
        public DateTime? PrintedOn { get; set; }

        [StringLength(100)]
        public string? PrintedBy { get; set; }
    }
}