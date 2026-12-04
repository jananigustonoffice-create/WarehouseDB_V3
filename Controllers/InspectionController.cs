using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using StoresManagementSystem.Data;
using StoresManagementSystem.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace StoresManagementSystem.Controllers
{
    public class InspectionController : Controller
    {
        private readonly StoresDbContext _context;

        public InspectionController(StoresDbContext context)
        {
            _context = context;
        }

        public IActionResult Index()
        {
            var model = new Inspection();
            return View(model);
        }

        [HttpGet]
        public async Task<JsonResult> GetInvoiceNumbers(string term)
        {
            var invoices = await _context.InvoiceDetails
                .Where(i => i.InvoiceNumber.Contains(term))
                .Select(i => i.InvoiceNumber)
                .Distinct()
                .Take(10)
                .ToListAsync();

            return Json(invoices);
        }

        [HttpGet]
        public async Task<JsonResult> GetLotNosByInvoice(string invoiceNumber)
        {
            var invoices = await _context.InvoiceDetails
                .Where(i => i.InvoiceNumber == invoiceNumber)
                .ToListAsync();

            if (invoices == null || !invoices.Any())
            {
                return Json(new List<string>());
            }

            var invoiceIds = invoices.Select(i => i.InvoiceID).ToList();

            var lotNos = await _context.InvoiceItemDetails
                .Where(ii => invoiceIds.Contains(ii.InvoiceID) && !string.IsNullOrEmpty(ii.LotNo))
                .Select(ii => ii.LotNo)
                .Distinct()
                .ToListAsync();

            return Json(lotNos);
        }

        [HttpGet]
        public async Task<JsonResult> GetInspectionResults(string invoiceNumber, string lotNo)
        {
            var invoiceIds = await _context.InvoiceDetails
                .Where(i => i.InvoiceNumber == invoiceNumber)
                .Select(i => i.InvoiceID)
                .ToListAsync();

            if (invoiceIds == null || !invoiceIds.Any())
            {
                return Json(new List<InspectionItem>());
            }

            var items = await _context.InvoiceItemDetails
                .Where(ii => invoiceIds.Contains(ii.InvoiceID) &&
                             ii.LotNo == lotNo &&
                             (ii.Status == "Inspection" || ii.Status.StartsWith("Inspection-")))
                .Select(ii => new InspectionItem
                {
                    SequenceNumber = ii.SequenceNumber,
                    ItemID = ii.ItemID,
                    RollNumber = ii.RollNumber,
                    Status = ii.Status,
                    PassQty = string.IsNullOrEmpty(ii.PassQty) ? "0" : ii.PassQty,
                    RejectQty = string.IsNullOrEmpty(ii.RejectQty) ? "0" : ii.RejectQty,
                    RollQty = ii.QtyMTS ?? 0
                })
                .ToListAsync();

            return Json(items);
        }

        // GET: Inspection/GetInspectionHistory - rolls already passed / failed, newest first
        [HttpGet]
        public async Task<JsonResult> GetInspectionHistory(string invoiceNumber, string lotNo, DateTime? fromDate, DateTime? toDate)
        {
            try
            {
                var q = _context.InvoiceItemDetails.Where(ii => ii.Status != null && ii.Status.StartsWith("Inspection-"));
                if (!string.IsNullOrWhiteSpace(invoiceNumber)) q = q.Where(ii => ii.Invoice.InvoiceNumber.Contains(invoiceNumber.Trim()));
                if (!string.IsNullOrWhiteSpace(lotNo)) q = q.Where(ii => ii.LotNo == lotNo.Trim());
                if (fromDate.HasValue) q = q.Where(ii => ii.UpdatedAt >= fromDate.Value.Date);
                if (toDate.HasValue) q = q.Where(ii => ii.UpdatedAt < toDate.Value.Date.AddDays(1));

                var rows = await q.OrderByDescending(ii => ii.UpdatedAt).Take(500)
                    .Select(ii => new
                    {
                        InvoiceNumber = ii.Invoice.InvoiceNumber,
                        ii.LotNo,
                        ii.SequenceNumber,
                        ii.RollNumber,
                        ItemCode = ii.Item.ItemCode,
                        ii.Status,
                        RollQty = ii.QtyMTS ?? 0,
                        ii.PassQty,
                        ii.RejectQty,
                        InspectedBy = ii.ModifiedBy,
                        InspectedOn = ii.UpdatedAt
                    }).ToListAsync();

                return Json(new
                {
                    success = true,
                    data = rows.Select(r => new
                    {
                        r.InvoiceNumber, r.LotNo, r.SequenceNumber, r.RollNumber, r.ItemCode,
                        status = r.Status.Substring("Inspection-".Length),
                        r.RollQty, r.PassQty, r.RejectQty, r.InspectedBy, r.InspectedOn
                    })
                });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Error: " + ex.Message });
            }
        }

        [HttpGet]
        public async Task<JsonResult> GetInvoiceIdByNumber(string invoiceNumber)
        {
            var invoice = await _context.InvoiceDetails
                .FirstOrDefaultAsync(i => i.InvoiceNumber == invoiceNumber);

            if (invoice != null)
            {
                return Json(new { invoiceId = invoice.InvoiceID });
            }

            return Json(new { invoiceId = 0 });
        }

  
        [HttpPost]
        public async Task<JsonResult> UpdateInspectionItem([FromBody] InspectionUpdateModel model)
        {
            if (model == null || string.IsNullOrEmpty(model.SequenceNumber))
            {
                return Json(new { success = false, message = "Invalid data: SequenceNumber is required." });
            }

            try
            {
                var item = await _context.InvoiceItemDetails
                    .FirstOrDefaultAsync(ii => ii.SequenceNumber == model.SequenceNumber);

                if (item != null)
                {
                    // Parse quantities with proper error handling
                    decimal passQty = 0;
                    decimal rejectQty = 0;
                    decimal rollQty = item.QtyMTS ?? 0;

                    if (!decimal.TryParse(model.PassQty, out passQty))
                    {
                        passQty = 0;
                    }

                    if (!decimal.TryParse(model.RejectQty, out rejectQty))
                    {
                        rejectQty = 0;
                    }

                    // Validation: Pass Qty cannot exceed Roll Qty
                    if (passQty > rollQty)
                    {
                        return Json(new
                        {
                            success = false,
                            message = $"Validation error: Pass Qty ({passQty}) cannot exceed Roll Qty ({rollQty}).",
                            validationError = true
                        });
                    }

                    // Validation: Pass Qty + Reject Qty cannot exceed Roll Qty
                    if (passQty + rejectQty > rollQty)
                    {
                        return Json(new
                        {
                            success = false,
                            message = $"Validation error: Pass Qty ({passQty}) + Reject Qty ({rejectQty}) cannot exceed Roll Qty ({rollQty}).",
                            validationError = true
                        });
                    }

                    // Update item with validated values
                    // Only change the status when one was sent. A qty-only edit sends no status,
                    // and overwriting with null left the roll with a NULL Status that broke
                    // every later read of that item ("Data is Null" while scanning in Issuing).
                    if (!string.IsNullOrWhiteSpace(model.Status))
                        item.Status = model.Status;
                    item.PassQty = passQty.ToString();
                    item.RejectQty = rejectQty.ToString();
                    item.UpdatedAt = DateTime.Now;
                    item.ModifiedBy = User.Identity?.Name ?? "System";

                    await _context.SaveChangesAsync();
                    return Json(new { success = true, message = "Inspection data updated successfully" });
                }
                else
                {
                    return Json(new { success = false, message = $"Item not found with SequenceNumber: {model.SequenceNumber}" });
                }
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Error updating data: " + ex.Message });
            }
        }

        [HttpPost]
        public async Task<JsonResult> PassEntireLot([FromBody] PassEntireLotModel model)
        {
            if (model == null || string.IsNullOrEmpty(model.InvoiceNumber) || string.IsNullOrEmpty(model.LotNo))
            {
                return Json(new { success = false, message = "Invalid data: InvoiceNumber and LotNo are required." });
            }

            try
            {
                var lotNo = model.LotNo.Trim();
                var invoiceIds = await _context.InvoiceDetails
                    .Where(i => i.InvoiceNumber == model.InvoiceNumber)
                    .Select(i => i.InvoiceID)
                    .ToListAsync();

                if (invoiceIds == null || !invoiceIds.Any())
                {
                    return Json(new { success = false, message = "No invoices found with the given invoice number." });
                }

                // Passing a lot passes ONLY the selected lot of the invoice - other lots are
                // left untouched so each lot can be inspected / passed on its own.
                // Only rolls moved to Inspection (scanned in Unloading) - the same set the screen lists - never Split,
                // Issued, Mismatch etc. rolls that happen to share the lot number.
                var allItemsInLot = await _context.InvoiceItemDetails
                    .Where(ii => invoiceIds.Contains(ii.InvoiceID) &&
                                 // THIS lot only (trimmed compare so stray spaces never cause a miss)
                                 ii.LotNo != null && ii.LotNo.Trim() == lotNo &&
                                 // every roll of the lot that is not issued / split / mismatched:
                                 // plain "Inspection", "Inspection-<result>", or already "Stored"
                                 // (a stored roll of the lot still needs its Inspection-Pass)
                                 (ii.Status == "Inspection" || ii.Status.StartsWith("Inspection-") || ii.Status == "Stored"))
                    .ToListAsync();

                // Filter out the items that were manually changed and should be excluded
                var itemsToUpdate = allItemsInLot
                    .Where(ii => !model.ExcludedSequenceNumbers.Contains(ii.SequenceNumber))
                    .ToList();

                if (itemsToUpdate == null || !itemsToUpdate.Any())
                {
                    return Json(new { success = true, message = "No remaining items to pass in this lot.", count = 0 });
                }

                // Update only the items that were NOT manually changed
                foreach (var item in itemsToUpdate)
                {
                    // Ensure all required properties are set and not null
                    item.Status = "Inspection-Pass";

                    // Handle RollQty which might be null
                    decimal rollQty = item.QtyMTS ?? 0;
                    item.PassQty = rollQty.ToString();
                    item.RejectQty = "0";

                    // Ensure UpdatedAt is set
                    item.UpdatedAt = DateTime.Now;
                    item.ModifiedBy = User.Identity?.Name ?? "System";

                    // Ensure other potentially required fields are not null
                    if (item.InvoiceID == 0)
                    {
                        // Find the correct InvoiceID for this item
                        var invoiceId = invoiceIds.FirstOrDefault();
                        if (invoiceId != 0)
                        {
                            item.InvoiceID = invoiceId;
                        }
                    }

                    // Ensure LotNo is set
                    if (string.IsNullOrEmpty(item.LotNo))
                    {
                        item.LotNo = model.LotNo;
                    }

                    // Ensure other required fields are not null
                    if (item.ItemID == 0)
                    {
                        item.ItemID = 1; // Set a default value if ItemID is required
                    }
                }

                await _context.SaveChangesAsync();

                return Json(new
                {
                    success = true,
                    message = $"Successfully marked {itemsToUpdate.Count} remaining items in lot {model.LotNo} of invoice {model.InvoiceNumber} as passed with full quantity.",
                    count = itemsToUpdate.Count
                });
            }
            catch (Exception ex)
            {
                // Log the full exception for debugging
                // In a real application, you would use proper logging
                System.Diagnostics.Debug.WriteLine($"Exception in PassEntireLot: {ex}");

                // Return a more detailed error message for debugging
                return Json(new
                {
                    success = false,
                    message = "Error updating lot: " + ex.Message,
                    stackTrace = ex.StackTrace
                });
                
            }
        }
    }

    // Model Definitions
    public class InspectionItem
    {
        public string SequenceNumber { get; set; }
        public int ItemID { get; set; }
        public string RollNumber { get; set; }
        public string Status { get; set; }
        public string PassQty { get; set; }
        public string RejectQty { get; set; }
        public decimal RollQty { get; set; }
    }

    public class InspectionUpdateModel
    {
        public string SequenceNumber { get; set; }
        public string Status { get; set; }
        public string PassQty { get; set; }
        public string RejectQty { get; set; }
    }

    public class PassEntireLotModel
    {
        public string InvoiceNumber { get; set; }
        public string LotNo { get; set; }
        public List<string> ExcludedSequenceNumbers { get; set; } = new List<string>();
    }
}

