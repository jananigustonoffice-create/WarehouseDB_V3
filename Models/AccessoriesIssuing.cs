using System;
using System.Collections.Generic;

namespace StoresManagementSystem.Models.AccessoriesIssuing
{
    /// <summary>Item for the Factory dropdowns (shows FactoryCode).</summary>
    public class FactoryItem
    {
        public string FactoryCode { get; set; }
        public string FactoryName { get; set; }
        public string Address { get; set; }
        public string Telephone { get; set; }
        public string Email { get; set; }
    }

    /// <summary>Item for the Buyer PO search/select. Style rides along for autofill.</summary>
    public class PurchaseOrderItem
    {
        public string BuyerPO { get; set; }
        public string Style { get; set; }
        public string Buyer { get; set; }
    }

    /// <summary>
    /// One row of the R Number dropdown. Carries Item Code / Name so the user
    /// can tell two similar sequence numbers apart before picking one.
    /// </summary>
    public class RNumberSuggestItem
    {
        public string RNumber { get; set; }     // AccessoriesDetails.SequenceNumber
        public string ItemCode { get; set; }
        public string ItemName { get; set; }
    }

    /// <summary>
    /// Everything auto-filled when an R Number is selected or typed.
    /// Colour name comes from ColorMasters, size code from SizeMasters.
    /// </summary>
    public class RNumberLookupResult
    {
        public bool Found { get; set; }
        public string Message { get; set; }

        public int SourceDetailId { get; set; }   // AccessoriesDetails.Id
        public string RNumber { get; set; }        // SequenceNumber
        public string ItemCode { get; set; }
        public string ItemName { get; set; }
        public string UOM { get; set; }

        public int? ColorId { get; set; }
        public string ColorName { get; set; }      // ColorMasters.ColorName
        public int? SizeId { get; set; }
        public string SizeCode { get; set; }       // SizeMasters.SizeCode

        public decimal Qty { get; set; }           // AccessoriesDetails.Qty
        public decimal? UpdateQty { get; set; }    // AccessoriesDetails.UpdateQty
        public decimal? IssuQty { get; set; }      // AccessoriesDetails.IssuQty

        // Qty returned against this barcode (AccessoriesReturns.RefNo) - added
        // back onto what can still be issued.
        public decimal ReturnQty { get; set; }

        // NoCount > 0: child barcodes were split off this row, and UpdateQty
        // holds what's left after splitting (0 = fully split, NOT "not counted").
        public bool IsSplitParent { get; set; }
    }

    /// <summary>A line the user has added to the issue grid.</summary>
    public class AccessoriesIssueLine
    {
        public int? SourceDetailId { get; set; }
        public string RNumber { get; set; }
        public string ItemCode { get; set; }
        public string ItemName { get; set; }
        public string UOM { get; set; }

        public int? ColorId { get; set; }
        public string ColorName { get; set; }
        public int? SizeId { get; set; }
        public string SizeCode { get; set; }

        public decimal Qty { get; set; }
        public decimal? UpdateQty { get; set; }
        public decimal IssuQty { get; set; }

        /// <summary>Free-text note typed per row; prints in the Remarks column.</summary>
        public string Remark { get; set; }
    }

    /// <summary>One PO + Style pair on an issue (an issue can carry several).</summary>
    public class IssuePoStyle
    {
        public string PONumber { get; set; }
        public string Style { get; set; }
        public string Colour { get; set; }
    }

    /// <summary>Full payload posted on Confirm Issue / Generate Packing List.</summary>
    public class AccessoriesIssueSubmitModel
    {
        /// <summary>"Production" or "InterFactory".</summary>
        public string IssueType { get; set; }

        /// <summary>Production: the issuing factory. InterFactory: the FROM factory.</summary>
        public string FactoryCode { get; set; }

        /// <summary>InterFactory only: the TO factory.</summary>
        public string ToFactoryCode { get; set; }

        public string MRNNumber { get; set; }

        /// <summary>
        /// InterFactory only: auto-generated at Confirm Issue (e.g. "TRF-000123"),
        /// since InterFactory transfers have no MRN Number to search/reprint by
        /// otherwise. Round-trips back from ConfirmIssue's response into
        /// GeneratePackingList so the first PDF and every later reprint print the
        /// same number.
        /// </summary>
        public string IssueNumber { get; set; }

        /// <summary>Production only: the production line the accessories are issued to.</summary>
        public string LineNo { get; set; }

        public string PONumber { get; set; }
        public string Style { get; set; }
        public string Colour { get; set; }
        public DateTime? IssueDate { get; set; }

        /// <summary>Typed on the Confirm Issue form (Production/Inter Factory tabs)
        /// so it prints as an actual value on the dispatch note / stores issuing
        /// note instead of a blank line for handwriting.</summary>
        public string NoOfPackages { get; set; }

        /// <summary>Every PO + Style pair entered ("+ Add more"). PONumber / Style
        /// above hold these joined with ", " for the history lists.</summary>
        public List<IssuePoStyle> PoStyles { get; set; } = new List<IssuePoStyle>();

        public List<AccessoriesIssueLine> Lines { get; set; } = new List<AccessoriesIssueLine>();
    }

    /// <summary>Data used to render/print a dispatch note (formerly "packing list").</summary>
    public class PackingListResult
    {
        public string PackingListNo { get; set; }
        public string IssueType { get; set; }
        public string FactoryCode { get; set; }
        public string ToFactoryCode { get; set; }
        public string MRNNumber { get; set; }
        public string IssueNumber { get; set; }
        public string LineNo { get; set; }
        public string PONumber { get; set; }
        public string Style { get; set; }
        public string NoOfPackages { get; set; }
        public string Colour { get; set; }
        public DateTime IssueDate { get; set; }
        public List<IssuePoStyle> PoStyles { get; set; } = new List<IssuePoStyle>();
        public List<AccessoriesIssueLine> Lines { get; set; } = new List<AccessoriesIssueLine>();

        // From-factory header block (company name/address/contact printed
        // centered at the top of the dispatch note, same as the physical
        // Dispatch Note Book).
        public string FactoryName { get; set; }
        public string FactoryAddress { get; set; }
        public string FactoryTelephone { get; set; }
        public string FactoryEmail { get; set; }

        // InterFactory only: the receiving factory's name/address for the "To" /
        // "Address" fields.
        public string ToFactoryName { get; set; }
        public string ToFactoryAddress { get; set; }
    }

    /// <summary>
    /// Result of importing a "Material Requirement and Allocation Chart" excel.
    /// Reference data only: feeds the PO / Style / Colour dropdowns, does not
    /// touch AccessoriesDetails or the R Number grid.
    /// </summary>
    public class MaterialRequirementUploadResult
    {
        public bool Success { get; set; }
        public string Message { get; set; }
        public int NewGroups { get; set; }
        public int NewDetailRows { get; set; }
        public int DuplicateDetailRows { get; set; }
        public int SkippedInvalidRows { get; set; }
    }

    /// <summary>One corrected stock line on the Barcode Mismatch tab.</summary>
    public class BarcodeMismatchLine
    {
        public int? SourceDetailId { get; set; }   // AccessoriesDetails.Id
        public string RNumber { get; set; }
        public string ItemCode { get; set; }
        public string ItemName { get; set; }
        public decimal Qty { get; set; }           // system qty, read-only
        public decimal UpdateQty { get; set; }     // currently recorded qty, read-only display

        /// <summary>Excess (+) box: added on top of Update Qty AND labeled with a
        /// new printable child barcode ("{RefNo}-{n}", same numbering as the
        /// Split screen) for physically tagging those extra units.</summary>
        public decimal ExcessQty { get; set; }

        /// <summary>Short (-) box: subtracted from Update Qty. No barcode is created.</summary>
        public decimal ShortQty { get; set; }
    }

    /// <summary>Payload posted from the Barcode Mismatch tab.</summary>
    public class BarcodeMismatchSubmitModel
    {
        public List<BarcodeMismatchLine> Lines { get; set; } = new List<BarcodeMismatchLine>();
    }

    /// <summary>Outcome of saving the Barcode Mismatch tab.</summary>
    public class BarcodeMismatchResult
    {
        public bool Success { get; set; }
        public string Message { get; set; }

        /// <summary>One entry per Excess(+) row saved - the new child barcode label
        /// to print immediately, same shape/fields as the Split screen's barcode.</summary>
        public List<ExcessBarcodeData> ExcessBarcodes { get; set; } = new List<ExcessBarcodeData>();
    }

    /// <summary>
    /// One excess barcode label - created for a positive Excess(+) correction on
    /// the Barcode Mismatch tab. Mirrors the Split screen's accessory barcode
    /// fields exactly so it renders with the same label layout/print CSS.
    /// Logged to AccessoriesExcessHistory (its own table, separate from
    /// AccessoriesSplitHistory) so it can be reprinted from Excess History.
    /// </summary>
    public class ExcessBarcodeData
    {
        public int Id { get; set; }                // AccessoriesExcessHistory.Id (for MarkExcessPrinted)
        public string ParentRNumber { get; set; }
        public string SequenceNumber { get; set; }  // new child Ref No, e.g. ACCF010000123-1
        public string ItemCode { get; set; }
        public string ItemName { get; set; }
        public string ColorName { get; set; }
        public string SizeName { get; set; }
        public string PONumber { get; set; }
        public string BatchNo { get; set; }
        public string ContainerNo { get; set; }
        public string UOM { get; set; }
        public decimal Qty { get; set; }            // = ExcessQty
        public string InvoiceNumber { get; set; }
        public string InvoiceDate { get; set; }
        public string ImpNo { get; set; }
        public string FactoryCode { get; set; }
        public string SupplierName { get; set; }
        public string BuyerName { get; set; }
    }

    /// <summary>One row of the Excess History list (paginated, 10/page).</summary>
    public class ExcessHistoryItem : ExcessBarcodeData
    {
        public DateTime CreatedDate { get; set; }
        public string CreatedBy { get; set; }
        public bool Printed { get; set; }
        public DateTime? PrintedOn { get; set; }
        public string PrintedBy { get; set; }
    }

    /// <summary>Paginated Excess History result.</summary>
    public class ExcessHistoryPage
    {
        public bool Success { get; set; } = true;
        public List<ExcessHistoryItem> Data { get; set; } = new List<ExcessHistoryItem>();
        public int Page { get; set; }
        public int PageSize { get; set; }
        public int TotalCount { get; set; }
    }

    /// <summary>Standard JSON envelope for AJAX responses.</summary>
    public class OperationResult
    {
        public bool Success { get; set; }
        public string Message { get; set; }
        public int HeaderId { get; set; }

        /// <summary>Set on a successful InterFactory ConfirmIssue: the
        /// auto-generated Issue Number the client should keep (and can later
        /// search/reprint by) since InterFactory has no MRN Number.</summary>
        public string IssueNumber { get; set; }
    }

    /// <summary>One row of the Production tab's issue history list.</summary>
    public class ProductionIssueHistoryItem
    {
        public int HeaderId { get; set; }
        public string MRNNumber { get; set; }
        public string FactoryCode { get; set; }
        public string LineNo { get; set; }
        public string PONumber { get; set; }
        public string Style { get; set; }
        public string Colour { get; set; }
        public DateTime IssueDate { get; set; }
        public DateTime CreatedDate { get; set; }
        public string CreatedBy { get; set; }
        public int RefCount { get; set; }
        public decimal TotalIssueQty { get; set; }
    }

    /// <summary>
    /// One row of the Inter Factory tab's issue history list. Searched by Ref
    /// No and Date (not MRN Number - Inter Factory transfers don't have one),
    /// identified on screen by the auto-generated Issue Number instead.
    /// </summary>
    public class InterFactoryIssueHistoryItem
    {
        public int HeaderId { get; set; }
        public string IssueNumber { get; set; }
        public string FactoryCode { get; set; }
        public string ToFactoryCode { get; set; }
        public string PONumber { get; set; }
        public string Style { get; set; }
        public string Colour { get; set; }
        public DateTime IssueDate { get; set; }
        public DateTime CreatedDate { get; set; }
        public string CreatedBy { get; set; }
        public int RefCount { get; set; }
        public decimal TotalIssueQty { get; set; }
    }
}