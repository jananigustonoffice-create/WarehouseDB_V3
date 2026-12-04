using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using StoresManagementSystem.Data;
using StoresManagementSystem.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using OfficeOpenXml;

namespace StoresManagementSystem.Controllers
{
    public class InvoiceSummaryController : Controller
    {
        private readonly StoresDbContext _context;

        public InvoiceSummaryController(StoresDbContext context)
        {
            _context = context;
        }

        // GET: InvoiceSummary - type=accessories opens straight into the
        // Accessories pane (chosen on the Fabric/Accessories popup on Home),
        // any other value (or none) defaults to the Fabric pane.
        public IActionResult Index(string type)
        {
            ViewBag.InitialType = string.Equals(type, "accessories", StringComparison.OrdinalIgnoreCase)
                ? "accessories" : "fabric";
            return View();
        }

        // GET: InvoiceSummary/Search - by InvoiceNumber (legacy) or by id (the
        // "All Fabric Invoices" / Alert lists pass id, since InvoiceNumber
        // alone isn't guaranteed unique).
        [HttpGet]
        public async Task<IActionResult> Search(string invoiceNumber, int? id = null)
        {
            if (!id.HasValue && string.IsNullOrEmpty(invoiceNumber))
            {
                return Json(new { success = false, message = "Please enter an invoice number" });
            }

            try
            {
                // Find the invoice
                var invoiceQuery = _context.InvoiceDetails
                    .Include(i => i.Supplier)
                    .Include(i => i.Factory)
                    .Include(i => i.Buyer)
                    .AsQueryable();

                var invoice = id.HasValue
                    ? await invoiceQuery.FirstOrDefaultAsync(i => i.InvoiceID == id.Value)
                    : await invoiceQuery.FirstOrDefaultAsync(i => i.InvoiceNumber == invoiceNumber);

                if (invoice == null)
                {
                    return Json(new { success = false, message = "Invoice not found" });
                }

                // Get invoice items
                var invoiceItems = await _context.InvoiceItemDetails
                    .Include(ii => ii.Item)
                    .Where(ii => ii.InvoiceID == invoice.InvoiceID)
                    .ToListAsync();

                // Reconciliation: is this roll's barcode actually put away in the
                // warehouse yet? Same rule as Inventory Status / Accessories
                // reconciliation - LocationRefNo resolving to a real Location row
                // means it's Stored; physical location comes from Location, not
                // the invoice (see Location Ref No convention used elsewhere).
                var refNos = invoiceItems
                    .Where(ii => !string.IsNullOrWhiteSpace(ii.LocationRefNo))
                    .Select(ii => ii.LocationRefNo.Trim())
                    .Distinct()
                    .ToList();
                var locations = refNos.Count > 0
                    ? await _context.Location.Where(l => refNos.Contains(l.SequenceNumber)).ToListAsync()
                    : new List<StoresManagementSystem.Models.Location>();
                var locByRef = locations
                    .Where(l => !string.IsNullOrWhiteSpace(l.SequenceNumber))
                    .GroupBy(l => l.SequenceNumber.Trim(), StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

                // Calculate summary data with corrected status checking
                var passCount = invoiceItems.Count(ii => ii.Status == "Inspection-Pass");
                var rejectCount = invoiceItems.Count(ii => ii.Status == "Inspection-Fail");
                var pendingCount = invoiceItems.Count(ii => ii.Status == "Stored");
                var totalQuantity = invoiceItems.Sum(ii => ii.QtyMTS ?? 0);
                var totalWeight = invoiceItems.Sum(ii => ii.NetWeightKG ?? 0);
                var storedCount = invoiceItems.Count(ii => !string.IsNullOrWhiteSpace(ii.LocationRefNo)
                    && locByRef.ContainsKey(ii.LocationRefNo.Trim()));

                // Return the data without rendering HTML - let the client handle it
                return Json(new
                {
                    success = true,
                    data = new
                    {
                        invoice = new
                        {
                            id = invoice.InvoiceID,
                            invoiceNumber = invoice.InvoiceNumber,
                            invoiceDate = invoice.InvoiceDate.ToString("yyyy-MM-dd"),
                            supplierName = invoice.Supplier?.SName ?? "",
                            factoryName = invoice.Factory?.FactoryName ?? "",
                            storesArea = invoice.StoresArea,
                            uom = invoice.UOM,
                            impNo = invoice.IMPNo,
                            cusdecNo = invoice.CUSDECNo
                        },
                        items = invoiceItems.Select(item =>
                        {
                            StoresManagementSystem.Models.Location loc = null;
                            if (!string.IsNullOrWhiteSpace(item.LocationRefNo))
                                locByRef.TryGetValue(item.LocationRefNo.Trim(), out loc);
                            var isStored = loc != null;

                            // Hold/Reject are just a normal Location whose Rack is
                            // literally named "Hold" / "Reject" - same convention as
                            // Accessories (see Location Ref No conventions). These are
                            // physical put-away state, distinct from the inspection
                            // PassQty/RejectQty/Status fields below.
                            var isSplitChild = (item.SequenceNumber ?? "").Contains('-')
                                || string.Equals(item.Status, "Split", StringComparison.OrdinalIgnoreCase);
                            var isLocationHold = isStored && string.Equals((loc.RackName ?? "").Trim(), "Hold", StringComparison.OrdinalIgnoreCase);
                            var isLocationReject = isStored && string.Equals((loc.RackName ?? "").Trim(), "Reject", StringComparison.OrdinalIgnoreCase);

                            return new
                            {
                                itemCode = item.Item?.ItemCode ?? "",
                                itemName = item.Item?.ItemName ?? "",
                                poNumber = item.PONumber,
                                rollNumber = item.RollNumber,
                                sequenceNumber = item.SequenceNumber,
                                lotNo = item.LotNo,
                                qtyMTS = item.QtyMTS?.ToString("F2") ?? "",
                                cutWidth = item.CutWidth?.ToString("F2") ?? "",
                                gsm = item.GSM?.ToString() ?? "",
                                netWeightKG = item.NetWeightKG?.ToString("F2") ?? "",
                                quality = item.Quality,
                                colour = item.Colour,
                                status = item.Status,
                                passQty = item.PassQty,
                                rejectQty = item.RejectQty,
                                issueQty = item.IssueQty,
                                returnQty = item.ReturnQty,
                                locationRefNo = item.LocationRefNo,
                                comment = item.Comment,
                                stored = isStored,
                                storedStatus = isStored ? "Stored" : "Not Stored",
                                isSplitChild = isSplitChild,
                                isLocationHold = isLocationHold,
                                isLocationReject = isLocationReject,
                                factoryCode = loc?.FactoryCode,
                                wareHouseCode = loc?.WareHouseCode,
                                rackName = loc?.RackName,
                                shellName = loc?.ShellName,
                                binName = loc?.BinName
                            };
                        }).ToList(),
                        totalItems = invoiceItems.Count,
                        passCount = passCount,
                        rejectCount = rejectCount,
                        pendingCount = pendingCount,
                        totalQuantity = totalQuantity,
                        storedCount = storedCount,
                        notStoredCount = invoiceItems.Count - storedCount
                    }
                });
            }
            catch (Exception)
            {
                return Json(new { success = false, message = "An error occurred while processing your request" });
            }
        }

        // GET: InvoiceSummary/GetFabricInvoices - paginated list of every
        // Fabric invoice ("All Fabric Invoices" tab, 10/page), mirroring
        // GetAccessoriesInvoices. search, when given, narrows it to invoice
        // numbers containing that text.
        [HttpGet]
        public async Task<IActionResult> GetFabricInvoices(int page = 1, int pageSize = 10, string search = null)
        {
            if (page < 1) page = 1;
            if (pageSize < 1) pageSize = 10;

            try
            {
                var query = _context.InvoiceDetails.AsQueryable();
                if (!string.IsNullOrWhiteSpace(search))
                {
                    query = query.Where(h => h.InvoiceNumber.Contains(search));
                }
                var total = await query.CountAsync();

                var headers = await query
                    .OrderByDescending(h => h.InvoiceID)
                    .Skip((page - 1) * pageSize)
                    .Take(pageSize)
                    .Select(h => new
                    {
                        h.InvoiceID,
                        h.InvoiceNumber,
                        h.InvoiceDate,
                        h.SCode,
                        h.FactoryCode,
                        TotalItems = _context.InvoiceItemDetails.Count(ii => ii.InvoiceID == h.InvoiceID),
                        TotalQuantity = _context.InvoiceItemDetails.Where(ii => ii.InvoiceID == h.InvoiceID).Sum(ii => (decimal?)ii.QtyMTS) ?? 0m
                    })
                    .ToListAsync();

                var supplierNames = await _context.Supplier.ToDictionaryAsync(s => s.SCode, s => s.SName);
                var factoryNames = await _context.Factory.ToDictionaryAsync(f => f.FactoryCode, f => f.FactoryName);

                var items = headers.Select(h => new
                {
                    id = h.InvoiceID,
                    invoiceNumber = h.InvoiceNumber,
                    invoiceDate = h.InvoiceDate.ToString("yyyy-MM-dd"),
                    supplierName = supplierNames.TryGetValue(h.SCode ?? "", out var sn) ? sn : h.SCode,
                    factoryName = factoryNames.TryGetValue(h.FactoryCode ?? "", out var fn) ? fn : h.FactoryCode,
                    totalItems = h.TotalItems,
                    totalQuantity = h.TotalQuantity
                });

                return Json(new
                {
                    success = true,
                    total,
                    page,
                    pageSize,
                    totalPages = Math.Max(1, (int)Math.Ceiling(total / (double)pageSize)),
                    items
                });
            }
            catch (Exception)
            {
                return Json(new { success = false, message = "An error occurred while loading invoices" });
            }
        }

        // GET: InvoiceSummary/GetFabricInvoiceAlerts - paginated list of Fabric
        // invoices that still have at least one item not yet put away (no
        // LocationRefNo), mirroring GetAccessoriesInvoiceAlerts.
        [HttpGet]
        public async Task<IActionResult> GetFabricInvoiceAlerts(int page = 1, int pageSize = 10)
        {
            if (page < 1) page = 1;
            if (pageSize < 1) pageSize = 10;

            try
            {
                var query = _context.InvoiceDetails
                    .Select(h => new
                    {
                        h.InvoiceID,
                        h.InvoiceNumber,
                        h.InvoiceDate,
                        h.SCode,
                        h.FactoryCode,
                        TotalItems = _context.InvoiceItemDetails.Count(ii => ii.InvoiceID == h.InvoiceID),
                        NotStoredCount = _context.InvoiceItemDetails.Count(ii => ii.InvoiceID == h.InvoiceID
                            && (ii.LocationRefNo == null || ii.LocationRefNo == ""))
                    })
                    .Where(h => h.NotStoredCount > 0);

                var total = await query.CountAsync();

                var headers = await query
                    .OrderByDescending(h => h.InvoiceID)
                    .Skip((page - 1) * pageSize)
                    .Take(pageSize)
                    .ToListAsync();

                var supplierNames = await _context.Supplier.ToDictionaryAsync(s => s.SCode, s => s.SName);
                var factoryNames = await _context.Factory.ToDictionaryAsync(f => f.FactoryCode, f => f.FactoryName);

                var items = headers.Select(h => new
                {
                    id = h.InvoiceID,
                    invoiceNumber = h.InvoiceNumber,
                    invoiceDate = h.InvoiceDate.ToString("yyyy-MM-dd"),
                    supplierName = supplierNames.TryGetValue(h.SCode ?? "", out var sn) ? sn : h.SCode,
                    factoryName = factoryNames.TryGetValue(h.FactoryCode ?? "", out var fn) ? fn : h.FactoryCode,
                    totalItems = h.TotalItems,
                    notStoredCount = h.NotStoredCount
                });

                return Json(new
                {
                    success = true,
                    total,
                    page,
                    pageSize,
                    totalPages = Math.Max(1, (int)Math.Ceiling(total / (double)pageSize)),
                    items
                });
            }
            catch (Exception)
            {
                return Json(new { success = false, message = "An error occurred while loading alerts" });
            }
        }

        // GET: InvoiceSummary/GetInvoiceSuggestions
        [HttpGet]
        public async Task<IActionResult> GetInvoiceSuggestions(string term)
        {
            if (string.IsNullOrEmpty(term) || term.Length < 3)
            {
                return Json(new List<string>());
            }

            try
            {
                var suggestions = await _context.InvoiceDetails
                    .Where(i => i.InvoiceNumber.Contains(term))
                    .Select(i => i.InvoiceNumber)
                    .Take(10)
                    .ToListAsync();

                return Json(suggestions);
            }
            catch (Exception)
            {
                return Json(new List<string>());
            }
        }

        // GET: InvoiceSummary/GetAccessoriesInvoices - paginated list of every
        // Accessories invoice (Accessories tab's landing table, 10/page).
        // search, when given, narrows it to invoice numbers containing that text.
        [HttpGet]
        public async Task<IActionResult> GetAccessoriesInvoices(int page = 1, int pageSize = 10, string search = null)
        {
            if (page < 1) page = 1;
            if (pageSize < 1) pageSize = 10;

            try
            {
                var query = _context.AccessoriesHeaders.AsQueryable();
                if (!string.IsNullOrWhiteSpace(search))
                {
                    query = query.Where(h => h.InvoiceNumber.Contains(search));
                }
                var total = await query.CountAsync();

                var headers = await query
                    .OrderByDescending(h => h.Id)
                    .Skip((page - 1) * pageSize)
                    .Take(pageSize)
                    .Select(h => new
                    {
                        h.Id,
                        h.InvoiceNumber,
                        h.InvoiceDate,
                        h.SupplierCode,
                        h.FactoryCode,
                        TotalItems = h.Details.Count,
                        TotalQuantity = h.Details.Sum(d => (decimal?)d.Qty) ?? 0m
                    })
                    .ToListAsync();

                var supplierNames = await _context.Supplier.ToDictionaryAsync(s => s.SCode, s => s.SName);
                var factoryNames = await _context.Factory.ToDictionaryAsync(f => f.FactoryCode, f => f.FactoryName);

                // Id is what identifies the row to click into - InvoiceNumber alone
                // isn't unique (e.g. many headers are literally typed "Open Stock"
                // for opening-balance entries with no real supplier invoice), so
                // using the text itself to look up the detail would always open
                // whichever one of those happens to be found first.
                var items = headers.Select(h => new
                {
                    id = h.Id,
                    invoiceNumber = h.InvoiceNumber,
                    invoiceDate = h.InvoiceDate.ToString("yyyy-MM-dd"),
                    supplierName = supplierNames.TryGetValue(h.SupplierCode ?? "", out var sn) ? sn : h.SupplierCode,
                    factoryName = factoryNames.TryGetValue(h.FactoryCode ?? "", out var fn) ? fn : h.FactoryCode,
                    totalItems = h.TotalItems,
                    totalQuantity = h.TotalQuantity
                });

                return Json(new
                {
                    success = true,
                    total,
                    page,
                    pageSize,
                    totalPages = Math.Max(1, (int)Math.Ceiling(total / (double)pageSize)),
                    items
                });
            }
            catch (Exception)
            {
                return Json(new { success = false, message = "An error occurred while loading invoices" });
            }
        }

        // GET: InvoiceSummary/GetAccessoriesInvoiceAlerts - paginated list of
        // Accessories invoices that still have at least one item barcoded
        // (received into AccessoriesDetails) but not yet put away (no
        // LocationRefNo) - same "Stored" rule as AccessoriesInventory.IsStored
        // and the Accessories reconciliation tab.
        [HttpGet]
        public async Task<IActionResult> GetAccessoriesInvoiceAlerts(int page = 1, int pageSize = 10)
        {
            if (page < 1) page = 1;
            if (pageSize < 1) pageSize = 10;

            try
            {
                var query = _context.AccessoriesHeaders
                    .Select(h => new
                    {
                        h.Id,
                        h.InvoiceNumber,
                        h.InvoiceDate,
                        h.SupplierCode,
                        h.FactoryCode,
                        TotalItems = h.Details.Count,
                        NotStoredCount = h.Details.Count(d => d.LocationRefNo == null || d.LocationRefNo == "")
                    })
                    .Where(h => h.NotStoredCount > 0);

                var total = await query.CountAsync();

                var headers = await query
                    .OrderByDescending(h => h.Id)
                    .Skip((page - 1) * pageSize)
                    .Take(pageSize)
                    .ToListAsync();

                var supplierNames = await _context.Supplier.ToDictionaryAsync(s => s.SCode, s => s.SName);
                var factoryNames = await _context.Factory.ToDictionaryAsync(f => f.FactoryCode, f => f.FactoryName);

                var items = headers.Select(h => new
                {
                    id = h.Id,
                    invoiceNumber = h.InvoiceNumber,
                    invoiceDate = h.InvoiceDate.ToString("yyyy-MM-dd"),
                    supplierName = supplierNames.TryGetValue(h.SupplierCode ?? "", out var sn) ? sn : h.SupplierCode,
                    factoryName = factoryNames.TryGetValue(h.FactoryCode ?? "", out var fn) ? fn : h.FactoryCode,
                    totalItems = h.TotalItems,
                    notStoredCount = h.NotStoredCount
                });

                return Json(new
                {
                    success = true,
                    total,
                    page,
                    pageSize,
                    totalPages = Math.Max(1, (int)Math.Ceiling(total / (double)pageSize)),
                    items
                });
            }
            catch (Exception)
            {
                return Json(new { success = false, message = "An error occurred while loading alerts" });
            }
        }

        // GET: InvoiceSummary/GetAccessoriesInvoiceDetail - roll-level detail for
        // one Accessories invoice, keyed by header Id (InvoiceNumber alone isn't
        // unique - many headers share the literal text "Open Stock" - so looking
        // this up by the display text would always open the wrong one of those).
        // Each row reports Stored/Not Stored plus the physical location broken
        // into Factory/Warehouse/Rack/Shell/Bin, and Qty/Update Qty/Issue Qty/
        // Hold Qty/Reject Qty/Balance Qty, same rules as the Inventory Status page.
        [HttpGet]
        public async Task<IActionResult> GetAccessoriesInvoiceDetail(int? id, string invoiceNumber)
        {
            if (!id.HasValue && string.IsNullOrWhiteSpace(invoiceNumber))
            {
                return Json(new { success = false, message = "Please provide an invoice to open" });
            }

            try
            {
                var header = id.HasValue
                    ? await _context.AccessoriesHeaders.FirstOrDefaultAsync(h => h.Id == id.Value)
                    : await _context.AccessoriesHeaders.FirstOrDefaultAsync(h => h.InvoiceNumber == invoiceNumber);

                if (header == null)
                {
                    return Json(new { success = false, message = "Invoice not found" });
                }

                var details = await _context.AccessoriesDetails
                    .Include(d => d.Color)
                    .Include(d => d.Size)
                    .Where(d => d.HeaderId == header.Id)
                    .ToListAsync();

                var supplierName = await _context.Supplier.Where(s => s.SCode == header.SupplierCode)
                    .Select(s => s.SName).FirstOrDefaultAsync() ?? header.SupplierCode;
                var factoryName = await _context.Factory.Where(f => f.FactoryCode == header.FactoryCode)
                    .Select(f => f.FactoryName).FirstOrDefaultAsync() ?? header.FactoryCode;

                // Location isn't a proper FK on AccessoriesDetails (LocationRefNo is
                // just a string matched to Location.SequenceNumber) - fetch only the
                // locations these rolls actually reference.
                var refNos = details.Where(d => !string.IsNullOrWhiteSpace(d.LocationRefNo))
                    .Select(d => d.LocationRefNo.Trim())
                    .Distinct()
                    .ToList();
                var locations = refNos.Count > 0
                    ? await _context.Location.Where(l => refNos.Contains(l.SequenceNumber)).ToListAsync()
                    : new List<StoresManagementSystem.Models.Location>();
                var locByRef = locations
                    .Where(l => !string.IsNullOrWhiteSpace(l.SequenceNumber))
                    .GroupBy(l => l.SequenceNumber.Trim(), StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

                decimal ParseQty(string s) =>
                    !string.IsNullOrWhiteSpace(s) && decimal.TryParse(s, out var v) ? v : 0m;

                var items = details.Select(d =>
                {
                    StoresManagementSystem.Models.Location loc = null;
                    if (!string.IsNullOrWhiteSpace(d.LocationRefNo))
                        locByRef.TryGetValue(d.LocationRefNo.Trim(), out loc);

                    var isStored = loc != null;
                    var isOnHold = string.Equals((loc?.RackName ?? "").Trim(), "Hold", StringComparison.OrdinalIgnoreCase);
                    var isRejected = string.Equals((loc?.RackName ?? "").Trim(), "Reject", StringComparison.OrdinalIgnoreCase);

                    var qty = d.Qty;
                    var rawUpdateQty = ParseQty(d.UpdateQty);
                    var issuQty = ParseQty(d.IssuQty);
                    // Same fallback rule as AccessoriesInventory.BaseQty: per row, if
                    // Update Qty is a real (non-zero) value use it, else (0 - whether
                    // never entered or explicitly counted as zero) fall back to that
                    // row's own originally received Qty. This is also what the "Update
                    // Qty" column itself shows now - previously it displayed the raw
                    // column (0 when never counted), which looked wrong next to a
                    // non-zero Qty/Balance.
                    // Split parent (NoCount > 0): Update Qty is what's left after
                    // splitting, so 0 there is a real 0 - not "never counted".
                    var baseQty = rawUpdateQty > 0 || (d.NoCount ?? 0) > 0 ? rawUpdateQty : qty;
                    var holdQty = isOnHold ? baseQty : 0m;
                    var rejectQty = isRejected ? baseQty : 0m;
                    var balanceQty = baseQty - (holdQty + rejectQty + issuQty);

                    return new
                    {
                        sequenceNumber = d.SequenceNumber,
                        itemCode = d.ItemCode,
                        itemName = d.ItemName,
                        poNumber = d.PONumber,
                        batchNo = d.BatchNo,
                        containerNo = d.ContainerNo,
                        colorName = d.Color != null ? d.Color.ColorName : null,
                        sizeName = d.Size != null ? d.Size.SizeCode : null,
                        uom = d.UOM,
                        qty,
                        updateQty = baseQty,
                        issuQty,
                        holdQty,
                        rejectQty,
                        balanceQty,
                        locationRefNo = d.LocationRefNo,
                        factoryCode = loc?.FactoryCode ?? header.FactoryCode,
                        wareHouseCode = loc?.WareHouseCode,
                        rackName = loc?.RackName,
                        shellName = loc?.ShellName,
                        binName = loc?.BinName,
                        stored = isStored,
                        status = isStored ? "Stored" : "Not Stored"
                    };
                }).ToList();

                var storedCount = items.Count(i => i.stored);

                return Json(new
                {
                    success = true,
                    data = new
                    {
                        invoice = new
                        {
                            id = header.Id,
                            invoiceNumber = header.InvoiceNumber,
                            invoiceDate = header.InvoiceDate.ToString("yyyy-MM-dd"),
                            supplierName,
                            factoryName,
                            impNo = header.ImpNo,
                            cusdecNo = header.CusDecNo
                        },
                        items,
                        totalItems = items.Count,
                        storedCount,
                        notStoredCount = items.Count - storedCount,
                        totalQuantity = details.Sum(d => d.Qty),
                        holdQtyTotal = items.Sum(i => i.holdQty),
                        rejectQtyTotal = items.Sum(i => i.rejectQty),
                        balanceQtyTotal = items.Sum(i => i.balanceQty)
                    }
                });
            }
            catch (Exception)
            {
                return Json(new { success = false, message = "An error occurred while loading invoice details" });
            }
        }

        // GET: InvoiceSummary/ExportToExcel
        [HttpGet]
        public async Task<IActionResult> ExportToExcel(string invoiceNumber)
        {
            if (string.IsNullOrEmpty(invoiceNumber))
            {
                return BadRequest("Invoice number is required");
            }

            try
            {
                // Find the invoice
                var invoice = await _context.InvoiceDetails
                    .Include(i => i.Supplier)
                    .Include(i => i.Factory)
                    .Include(i => i.Buyer)
                    .FirstOrDefaultAsync(i => i.InvoiceNumber == invoiceNumber);

                if (invoice == null)
                {
                    return NotFound("Invoice not found");
                }

                // Get invoice items
                var invoiceItems = await _context.InvoiceItemDetails
                    .Include(ii => ii.Item)
                    .Where(ii => ii.InvoiceID == invoice.InvoiceID)
                    .ToListAsync();

                // Create Excel file
                using (var package = new ExcelPackage())
                {
                    // Add a new worksheet to the empty workbook
                    var worksheet = package.Workbook.Worksheets.Add("Invoice Items");

                    // Add headers
                    worksheet.Cells["A1"].Value = "Invoice Number";
                    worksheet.Cells["B1"].Value = "Invoice Date";
                    worksheet.Cells["C1"].Value = "Supplier";
                    worksheet.Cells["D1"].Value = "Factory";
                    worksheet.Cells["E1"].Value = "Item Code";
                    worksheet.Cells["F1"].Value = "Item Name";
                    worksheet.Cells["G1"].Value = "PO Number";
                    worksheet.Cells["H1"].Value = "Roll Number";
                    worksheet.Cells["I1"].Value = "Lot No";
                    worksheet.Cells["J1"].Value = "Quantity (MTS)";
                    worksheet.Cells["K1"].Value = "Cut Width";
                    worksheet.Cells["L1"].Value = "GSM";
                    worksheet.Cells["M1"].Value = "Net Weight (KG)";
                    worksheet.Cells["N1"].Value = "Quality";
                    worksheet.Cells["O1"].Value = "Colour";
                    worksheet.Cells["P1"].Value = "Status";
                    worksheet.Cells["Q1"].Value = "Pass Qty";
                    worksheet.Cells["R1"].Value = "Reject Qty";
                    worksheet.Cells["S1"].Value = "Issue Qty";
                    worksheet.Cells["T1"].Value = "Return Qty";
                    worksheet.Cells["U1"].Value = "Location Ref No";
                    worksheet.Cells["V1"].Value = "Comment";

                    // Add invoice info
                    worksheet.Cells["A2"].Value = invoice.InvoiceNumber;
                    worksheet.Cells["B2"].Value = invoice.InvoiceDate.ToString("yyyy-MM-dd");
                    worksheet.Cells["C2"].Value = invoice.Supplier?.SName ?? "";
                    worksheet.Cells["D2"].Value = invoice.Factory?.FactoryName ?? "";

                    // Add invoice items
                    int row = 3;
                    foreach (var item in invoiceItems)
                    {
                        worksheet.Cells[$"A{row}"].Value = invoice.InvoiceNumber;
                        worksheet.Cells[$"B{row}"].Value = invoice.InvoiceDate.ToString("yyyy-MM-dd");
                        worksheet.Cells[$"C{row}"].Value = invoice.Supplier?.SName ?? "";
                        worksheet.Cells[$"D{row}"].Value = invoice.Factory?.FactoryName ?? "";
                        worksheet.Cells[$"E{row}"].Value = item.Item?.ItemCode ?? "";
                        worksheet.Cells[$"F{row}"].Value = item.Item?.ItemName ?? "";
                        worksheet.Cells[$"G{row}"].Value = item.PONumber ?? "";
                        worksheet.Cells[$"H{row}"].Value = item.RollNumber ?? "";
                        worksheet.Cells[$"I{row}"].Value = item.LotNo ?? "";
                        worksheet.Cells[$"J{row}"].Value = item.QtyMTS;
                        worksheet.Cells[$"K{row}"].Value = item.CutWidth;
                        worksheet.Cells[$"L{row}"].Value = item.GSM;
                        worksheet.Cells[$"M{row}"].Value = item.NetWeightKG;
                        worksheet.Cells[$"N{row}"].Value = item.Quality ?? "";
                        worksheet.Cells[$"O{row}"].Value = item.Colour ?? "";
                        worksheet.Cells[$"P{row}"].Value = item.Status ?? "";
                        worksheet.Cells[$"Q{row}"].Value = item.PassQty;
                        worksheet.Cells[$"R{row}"].Value = item.RejectQty;
                        worksheet.Cells[$"S{row}"].Value = item.IssueQty;
                        worksheet.Cells[$"T{row}"].Value = item.ReturnQty;
                        worksheet.Cells[$"U{row}"].Value = item.LocationRefNo ?? "";
                        worksheet.Cells[$"V{row}"].Value = item.Comment ?? "";
                        row++;
                    }

                    // Check if we need to add an empty roll item row
                    // This ensures that if there are no items with empty roll numbers in the database,
                    // we still add one to match the UI representation
                    bool hasEmptyRollItem = invoiceItems.Any(ii => string.IsNullOrWhiteSpace(ii.RollNumber));

                    if (!hasEmptyRollItem && invoiceItems.Any())
                    {
                        // Add a row for empty roll item
                        worksheet.Cells[$"A{row}"].Value = invoice.InvoiceNumber;
                        worksheet.Cells[$"B{row}"].Value = invoice.InvoiceDate.ToString("yyyy-MM-dd");
                        worksheet.Cells[$"C{row}"].Value = invoice.Supplier?.SName ?? "";
                        worksheet.Cells[$"D{row}"].Value = invoice.Factory?.FactoryName ?? "";
                        worksheet.Cells[$"E{row}"].Value = "";  // Empty Item Code
                        worksheet.Cells[$"F{row}"].Value = "";  // Empty Item Name
                        worksheet.Cells[$"G{row}"].Value = "";  // Empty PO Number
                        worksheet.Cells[$"H{row}"].Value = "";  // Empty Roll Number
                        worksheet.Cells[$"I{row}"].Value = "";  // Empty Lot No
                        worksheet.Cells[$"J{row}"].Value = "";  // Empty Quantity
                        worksheet.Cells[$"K{row}"].Value = "";  // Empty Cut Width
                        worksheet.Cells[$"L{row}"].Value = "";  // Empty GSM
                        worksheet.Cells[$"M{row}"].Value = "";  // Empty Net Weight
                        worksheet.Cells[$"N{row}"].Value = "";  // Empty Quality
                        worksheet.Cells[$"O{row}"].Value = "";  // Empty Colour
                        worksheet.Cells[$"P{row}"].Value = "";  // Empty Status
                        worksheet.Cells[$"Q{row}"].Value = "";  // Empty Pass Qty
                        worksheet.Cells[$"R{row}"].Value = "";  // Empty Reject Qty
                        worksheet.Cells[$"S{row}"].Value = "";  // Empty Issue Qty
                        worksheet.Cells[$"T{row}"].Value = "";  // Empty Return Qty
                        worksheet.Cells[$"U{row}"].Value = "";  // Empty Location Ref No
                        worksheet.Cells[$"V{row}"].Value = "";  // Empty Comment
                        row++;
                    }

                    // Format headers
                    using (var range = worksheet.Cells["A1:V1"])
                    {
                        range.Style.Font.Bold = true;
                        range.Style.Fill.PatternType = OfficeOpenXml.Style.ExcelFillStyle.Solid;
                        range.Style.Fill.BackgroundColor.SetColor(System.Drawing.Color.LightGray);
                    }

                    // Auto-fit columns
                    worksheet.Cells[worksheet.Dimension.Address].AutoFitColumns();

                    // Convert to byte array
                    var fileBytes = package.GetAsByteArray();

                    // Return the Excel file
                    return File(
                        fileBytes,
                        "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                        $"Invoice_{invoiceNumber}_{DateTime.Now:yyyyMMdd}.xlsx"
                    );
                }
            }
            catch (Exception ex)
            {
                return StatusCode(500, $"Internal server error: {ex.Message}");
            }
        }
    }
}