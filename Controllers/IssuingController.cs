using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using StoresManagementSystem.Data;
using StoresManagementSystem.Models;
using System;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Data;
using System.Globalization;

namespace StoresManagementSystem.Controllers
{
    public class IssuingController : Controller
    {
        private readonly StoresDbContext _context;

        public IssuingController(StoresDbContext context)
        {
            _context = context;
        }

        // GET: Issuing
        public async Task<IActionResult> Index()
        {
            try
            {
                var factories = await _context.Factory.ToListAsync();
                ViewBag.Factories = factories;
                // From Factory is the logged-in user's factory
                ViewBag.UserFactoryCode = User.FindFirst("FactoryCode")?.Value ?? "";
                ViewBag.TodayDate = DateTime.Now.ToString("yyyy-MM-ddTHH:mm");

                string nextTransactionId = await GenerateNextTransactionId();

                ViewBag.NextTransactionId = nextTransactionId;
                return View(new List<Issuing>());
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error in Issuing.Index: {ex.Message}");
                return View("Error", new ErrorViewModel { RequestId = Activity.Current?.Id ?? HttpContext.TraceIdentifier });
            }
        }

        // GET: Issuing/Split?type=fabric|accessories
        // Standalone Split screen (Module Management -> Split), independent of
        // the MRN scanning flow above - splitting a roll/Ref No only ever needed
        // the barcode/Ref No itself, never the location context it used to be
        // nested under.
        public IActionResult Split(string type)
        {
            ViewBag.SplitType = string.Equals(type, "accessories", StringComparison.OrdinalIgnoreCase) ? "accessories" : "fabric";
            return View();
        }

        // GET: Issuing/GetWarehouses/FACTORY_CODE
        [HttpGet]
        public async Task<IActionResult> GetWarehouses(string factoryCode)
        {
            if (string.IsNullOrEmpty(factoryCode))
                return Json(new { success = false, message = "Factory code is required" });

            try
            {
                var warehouses = await _context.WareHouse
                    .Where(w => w.FactoryCode == factoryCode)
                    .ToListAsync();
                return Json(new { success = true, warehouses });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = $"Error: {ex.Message}" });
            }
        }

        // GET: Issuing/GetLocations
        [HttpGet]
        public async Task<IActionResult> GetLocations(string warehouseCode, string factoryCode)
        {
            try
            {
                var query = _context.Location.AsQueryable();

                if (!string.IsNullOrEmpty(warehouseCode))
                    query = query.Where(l => l.WareHouseCode == warehouseCode);

                if (!string.IsNullOrEmpty(factoryCode))
                    query = query.Where(l => l.FactoryCode == factoryCode);

                var locations = await query
                    .Where(l => l.ActiveStatus)
                    .Select(l => new
                    {
                        l.LocationID,
                        l.SequenceNumber,
                        l.RackName,
                        l.ShellName,
                        l.BinName,
                        l.WareHouseCode,
                        l.FactoryCode,
                        DisplayName = (l.RackName ?? "") +
                                      (!string.IsNullOrEmpty(l.ShellName) ? "-" + l.ShellName : "") +
                                      (!string.IsNullOrEmpty(l.BinName) ? "-" + l.BinName : "")
                    })
                    .OrderBy(l => l.SequenceNumber)
                    .ToListAsync();

                return Json(new { success = true, locations });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = $"Error: {ex.Message}" });
            }
        }

        // GET: Issuing/GetFactoriesForTransfer
        [HttpGet]
        public async Task<IActionResult> GetFactoriesForTransfer(string fromFactoryCode, string transferType)
        {
            try
            {
                var factories = await _context.Factory.ToListAsync();

                if (transferType == "same")
                {
                    var selectedFactory = factories.FirstOrDefault(f => f.FactoryCode == fromFactoryCode);
                    return Json(new
                    {
                        success = true,
                        factories = selectedFactory != null ? new[] { selectedFactory } : new Factory[0]
                    });
                }
                else
                {
                    var factoryList = factories.Select(f => new
                    {
                        FactoryCode = f.FactoryCode,
                        FactoryName = f.FactoryName
                    }).ToList();
                    return Json(new { success = true, factories = factoryList });
                }
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = $"Error: {ex.Message}" });
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Create([FromBody] Issuing issuing)
        {
            try
            {
                if (string.IsNullOrEmpty(issuing.FromFactoryCode))
                    return Json(new { success = false, message = "From Factory is required" });

                bool isSameFactoryTransfer = !string.IsNullOrEmpty(issuing.ToWarehouseCode) && issuing.ToWarehouseCode != "0";
                bool isInterFactoryTransfer = !string.IsNullOrEmpty(issuing.ToFactoryCode) && issuing.ToFactoryCode != "0";

                if (isSameFactoryTransfer)
                {
                    issuing.ToFactoryCode = "0";
                    var warehouse = await _context.WareHouse
                        .FirstOrDefaultAsync(w => w.WareHouseCode == issuing.ToWarehouseCode);
                    if (warehouse == null)
                        return Json(new { success = false, message = $"Warehouse '{issuing.ToWarehouseCode}' not found" });
                    if (issuing.FromFactoryCode != warehouse.FactoryCode)
                        return Json(new { success = false, message = "Selected warehouse does not belong to the selected factory" });
                }
                else if (isInterFactoryTransfer)
                {
                    issuing.ToWarehouseCode = "0";
                    if (string.IsNullOrEmpty(issuing.ToFactoryCode))
                        return Json(new { success = false, message = "To Factory is required for inter factory transfer" });
                    if (issuing.ToFactoryCode == issuing.FromFactoryCode)
                        return Json(new { success = false, message = "To Factory must be different from From Factory" });
                }
                else
                {
                    return Json(new { success = false, message = "Invalid transfer type." });
                }

                issuing.CreatedDate = DateTime.Now;
                issuing.CreatedBy = User.Identity?.Name ?? "System";
                // The ID shown on the page was read when it loaded and can already be taken
                // (two saves of the same page produced TRN00010 twice) - always assign a fresh one.
                issuing.TransactionOrderId = await GenerateNextTransactionId();

                _context.Add(issuing);
                await _context.SaveChangesAsync();

                return Json(new { success = true, message = "Fabric issued successfully!", transactionId = issuing.TransactionOrderId });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = $"Error: {ex.Message}" });
            }
        }

        // GET: Issuing/GetNextTransactionId
        [HttpGet]
        public async Task<IActionResult> GetNextTransactionId()
        {
            try
            {
                var nextId = await GenerateNextTransactionId();
                return Json(new { success = true, nextId = nextId });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = $"Error: {ex.Message}" });
            }
        }

        // GET: Issuing/GetFilteredData
        [HttpGet]
        public async Task<IActionResult> GetFilteredData(DateTime? fromDate, DateTime? toDate, string transferType, string fromFactoryCode = null, string search = null)
        {
            try
            {
                var query = _context.Issuing
                    .Include(i => i.FromFactory)
                    .Include(i => i.ToFactory)
                    .Include(i => i.ToWarehouse)
                    .AsQueryable();

                if (fromDate.HasValue)
                    query = query.Where(i => i.TransactionDate >= fromDate.Value.Date);
                if (toDate.HasValue)
                    query = query.Where(i => i.TransactionDate < toDate.Value.Date.AddDays(1));
                if (!string.IsNullOrEmpty(fromFactoryCode))
                    query = query.Where(i => i.FromFactoryCode == fromFactoryCode);
                if (!string.IsNullOrWhiteSpace(search))
                    query = query.Where(i => i.TransactionOrderId.Contains(search.Trim()));

                if (!string.IsNullOrEmpty(transferType))
                {
                    if (transferType == "same")
                        query = query.Where(i => i.ToFactoryCode == "0");
                    else if (transferType == "inter")
                        query = query.Where(i => i.ToFactoryCode != "0" && i.ToFactoryCode != null);
                }

                var issuingData = await query
                    .OrderByDescending(i => i.TransactionDate)
                    .Take(500)
                    .Select(i => new
                    {
                        i.Id,
                        i.TransactionOrderId,
                        i.TransactionDate,
                        i.FromFactoryCode,
                        i.ToFactoryCode,
                        i.ToWarehouseCode,
                        i.Remarks,
                        i.CreatedBy,
                        FromFactory = i.FromFactory == null ? null : new { i.FromFactory.FactoryName },
                        ToFactory = i.ToFactory == null ? null : new { i.ToFactory.FactoryName },
                        ToWarehouse = i.ToWarehouse == null ? null : new { i.ToWarehouse.WareHouseName }
                    })
                    .ToListAsync();

                return Json(new { success = true, data = issuingData });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = $"Error: {ex.Message}" });
            }
        }

        // GET: Issuing/GetMRNData
        [HttpGet]
        public async Task<IActionResult> GetMRNData(DateTime? fromDate, DateTime? toDate, string factoryCode)
        {
            try
            {
                DateTime? normalizedFromDate = fromDate?.Date;
                DateTime? normalizedToDate = toDate?.Date.AddDays(1).AddTicks(-1);

                var query = _context.MRNMasters.AsQueryable();

                if (normalizedFromDate.HasValue)
                    query = query.Where(m => m.MRNDate >= normalizedFromDate.Value);
                if (normalizedToDate.HasValue)
                    query = query.Where(m => m.MRNDate <= normalizedToDate.Value);
                if (!string.IsNullOrEmpty(factoryCode))
                    query = query.Where(m => m.FactoryCode == factoryCode);

                var mrnData = await query
                    .Include(m => m.Factory)
                    .Include(m => m.Buyer)
                    .OrderByDescending(m => m.MRNDate)
                    .Select(m => new
                    {
                        m.MRNId,
                        m.MRNNo,
                        m.MRNDate,
                        FactoryName = m.Factory != null ? m.Factory.FactoryName : "",
                        ProductionLine = m.ProductionLine,
                        // Every Buyer PO requested on this MRN (an MRN can span several POs) -
                        // shown as the PO column on the MRN Filter table. Named "Pos" (not
                        // "POs") so System.Text.Json's camelCase policy converts it
                        // predictably to "pos" instead of an ambiguous "pOs".
                        Pos = m.MRNDetails
                            .Where(d => d.BuyerPO != null && d.BuyerPO != "")
                            .Select(d => d.BuyerPO)
                            .Distinct()
                            .ToList()
                    })
                    .ToListAsync();

                return Json(new { success = true, data = mrnData });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = $"Error: {ex.Message}" });
            }
        }

        // GET: Issuing/GetMRNDetails
        [HttpGet]
        public async Task<IActionResult> GetMRNDetails(int mrnId)
        {
            try
            {
                var allDetails = await _context.MRNDetails
                    .Where(d => d.MRNId == mrnId)
                    .ToListAsync();

                if (allDetails.Any())
                {
                    var firstDetail = allDetails.First();
                    Console.WriteLine($"MRN Detail - OrderQty: {firstDetail.OrderQty}, BalanceReceived: {firstDetail.BalanceReceived}, RequestLength: {firstDetail.RequestLength}");
                }

                // A combined-PO MRN has one detail line per (Buyer PO, item). Issuing
                // works per item (scanning, ticking, balances), so lines of the same
                // item are shown as ONE row: quantities are summed and the Buyer POs
                // are listed together. Used by both same-factory and inter-factory issuing.
                var mrnDetails = (await _context.MRNDetails
                    .Where(d => d.MRNId == mrnId)
                    .OrderBy(d => d.DetailId)
                    .ToListAsync())
                    .GroupBy(d => (d.ItemCode ?? "").Trim(), StringComparer.OrdinalIgnoreCase)
                    .Select(g =>
                    {
                        var first = g.First();
                        string Join(IEnumerable<string> v) => string.Join(", ", v.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).Distinct(StringComparer.OrdinalIgnoreCase));
                        return new
                        {
                            first.DetailId,
                            first.MRNId,
                            BuyerPO = Join(g.Select(d => d.BuyerPO)),
                            first.ItemCode,
                            first.ItemName,
                            Quality = Join(g.Select(d => d.Quality)),
                            Color = Join(g.Select(d => d.Color)),
                            MakerRefNo = Join(g.Select(d => d.MakerRefNo)),
                            OrderQty = g.Sum(d => d.OrderQty),
                            BalanceReceived = g.Sum(d => d.BalanceReceived),
                            // Qty already issued against this MRN item by earlier Process
                            // runs (kept in CurrentReceived).
                            PreviouslyIssued = g.Sum(d => d.CurrentReceived),
                            RequestLength = g.Sum(d => d.RequestLength)
                        };
                    })
                    .ToList();

                return Json(new { success = true, data = mrnDetails });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = $"Error: {ex.Message}" });
            }
        }

        // GET: Issuing/ValidateRollBarcode
        [HttpGet]
        public async Task<IActionResult> ValidateRollBarcode(string barcode, string itemCode)
        {
            try
            {
                var item = await _context.ItemMaster
                    .FirstOrDefaultAsync(i => i.ItemCode == itemCode);
                if (item == null)
                    return Json(new { success = false, message = "Item code not found" });

                var invoiceItems = await _context.InvoiceItemDetails
                    .Where(ii => ii.ItemID == item.ItemID)
                    .ToListAsync();
                var barcodeExists = invoiceItems.Any(ii => ii.SequenceNumber == barcode);

                if (!barcodeExists)
                    return Json(new { success = false, message = $"Roll barcode '{barcode}' is not associated with item code '{itemCode}'" });

                return Json(new { success = true, message = "Roll barcode is valid" });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = $"Error: {ex.Message}" });
            }
        }

        // GET: Issuing/GetRollDetails
        [HttpGet]
        public async Task<IActionResult> GetRollDetails(string barcode)
        {
            try
            {
                var invoiceItem = await _context.InvoiceItemDetails
                    .FirstOrDefaultAsync(ii => ii.SequenceNumber == barcode);
                if (invoiceItem == null)
                    return Json(new { success = false, message = "Roll barcode not found" });

                var item = await _context.ItemMaster
                    .FirstOrDefaultAsync(i => i.ItemID == invoiceItem.ItemID);


                return Json(new
                {
                    success = true,
                    data = new
                    {
                        barcode = barcode,
                        itemCode = item?.ItemCode ?? "",
                        itemName = item?.ItemName ?? "",
                        quality = invoiceItem.Quality ?? "",
                        colour = invoiceItem.Colour ?? "",
                        qtyMTS = invoiceItem.QtyMTS ?? 0,
                        // What's left on the roll (QtyMTS - IssueQty + ReturnQty) - the
                        // Split screen splits from this, not raw QtyMTS.
                        availableQty = FabricBalance(invoiceItem),
                        noCount = invoiceItem.NoCount ?? 0,
                        lotNo = invoiceItem.LotNo ?? ""
                    }
                });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = $"Error: {ex.Message}" });
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ProcessScannedItems([FromBody] ProcessScannedItemsModel model)
        {
            try
            {
                if (model == null || model.Locations == null || model.Locations.Count == 0)
                    return Json(new { success = false, message = "No location data provided" });

                var processedRolls = new List<object>();
                var skippedRolls = new List<object>();
                var transactionOrderId = await GenerateNextTransactionId();

                var firstLocation = model.Locations.First();
                bool isInterFactoryTransfer = !string.IsNullOrEmpty(firstLocation.ToFactoryCode);

                Issuing issuingRecord;

                if (isInterFactoryTransfer)
                {
                    var fromFactory = await _context.Factory.FirstOrDefaultAsync(f => f.FactoryCode == model.FromFactoryCode);
                    if (fromFactory == null)
                        return Json(new { success = false, message = $"From factory not found." });

                    var toFactory = await _context.Factory.FirstOrDefaultAsync(f => f.FactoryCode == firstLocation.ToFactoryCode);
                    if (toFactory == null)
                        return Json(new { success = false, message = $"To factory not found." });

                    issuingRecord = new Issuing
                    {
                        TransactionOrderId = transactionOrderId,
                        FromFactoryCode = fromFactory.FactoryCode,
                        ToFactoryCode = toFactory.FactoryCode,
                        ToWarehouseCode = "0",
                        TransactionDate = DateTime.Now,
                        Remarks = $"Processed {model.Locations.Sum(l => l.Rolls.Count)} rolls for inter-factory transfer from {fromFactory.FactoryName} to {toFactory.FactoryName}",
                        CreatedBy = User.Identity?.Name ?? "System",
                        CreatedDate = DateTime.Now
                    };
                }
                else
                {
                    var warehouse = await _context.WareHouse.FirstOrDefaultAsync(w => w.WareHouseCode == firstLocation.WarehouseCode);
                    if (warehouse == null)
                        return Json(new { success = false, message = $"Warehouse not found." });

                    issuingRecord = new Issuing
                    {
                        TransactionOrderId = transactionOrderId,
                        FromFactoryCode = warehouse.FactoryCode,
                        ToFactoryCode = "0",
                        ToWarehouseCode = warehouse.WareHouseCode,
                        TransactionDate = DateTime.Now,
                        Remarks = $"Processed {model.Locations.Sum(l => l.Rolls.Count)} rolls for warehouse {warehouse.WareHouseName}",
                        CreatedBy = User.Identity?.Name ?? "System",
                        CreatedDate = DateTime.Now
                    };
                }

                _context.Add(issuingRecord);
                await _context.SaveChangesAsync();

                var issuingDetails = new List<IssuingDetail>();
                var mrnItemDetailsDict = new Dictionary<string, MRNItemDetails>();
                if (model.MRNItems != null)
                {
                    foreach (var mrnItem in model.MRNItems)
                        mrnItemDetailsDict[mrnItem.ItemCode] = mrnItem;
                }

                var scannedQuantitiesDict = new Dictionary<string, decimal>();
                var scannedRollsDict = new Dictionary<string, List<RollInfo>>();

                foreach (var location in model.Locations)
                {
                    foreach (var roll in location.Rolls)
                    {
                        if (string.IsNullOrEmpty(roll.Barcode))
                        {
                            skippedRolls.Add(new { barcode = roll.Barcode, status = "Invalid", reason = "Empty barcode" });
                            continue;
                        }

                        // Split rolls ("<parent>-1", ...) are real rolls with their own
                        // row and qty, so they are issued like any other roll. (They
                        // used to be skipped, which left a split roll's issue unrecorded -
                        // and since a split now closes the parent, the remaining qty only
                        // exists on the new "-n" roll.)
                        {
                            var invoiceItem = await _context.InvoiceItemDetails
                                .Include(ii => ii.Item)
                                .FirstOrDefaultAsync(ii => ii.SequenceNumber == roll.Barcode);

                            if (invoiceItem != null && (invoiceItem.NoCount ?? 0) > 0 && FabricBalance(invoiceItem) <= 0)
                            {
                                skippedRolls.Add(new { barcode = roll.Barcode, status = "Skipped", reason = "Roll was split - its qty is on the new split barcodes. Scan those instead." });
                            }
                            else if (invoiceItem != null && FabricBalance(invoiceItem) <= 0)
                            {
                                // A repeated Process click (or a roll issued elsewhere) must
                                // not issue the same roll again.
                                skippedRolls.Add(new { barcode = roll.Barcode, status = "Skipped", reason = "Roll already issued." });
                            }
                            else if (invoiceItem != null)
                            {
                                MRNItemDetails mrnItemDetails = null;
                                string itemCode = invoiceItem.Item?.ItemCode ?? "";

                                if (mrnItemDetailsDict.TryGetValue(itemCode, out mrnItemDetails))
                                {
                                    if (!scannedQuantitiesDict.ContainsKey(itemCode))
                                    {
                                        scannedQuantitiesDict[itemCode] = 0;
                                        scannedRollsDict[itemCode] = new List<RollInfo>();
                                    }
                                    scannedQuantitiesDict[itemCode] += invoiceItem.QtyMTS ?? 0;
                                    scannedRollsDict[itemCode].Add(new RollInfo
                                    {
                                        Barcode = roll.Barcode,
                                        Quantity = invoiceItem.QtyMTS ?? 0,
                                        LotNo = invoiceItem.LotNo ?? ""
                                    });
                                }

                                var issuingDetail = new IssuingDetail
                                {
                                    IssuingId = issuingRecord.Id,
                                    LocationBarcode = model.LocationSequenceNumber ?? location.Location ?? "", // location scanning removed - blank
                                    RollBarcode = roll.Barcode,
                                    ItemCode = mrnItemDetails?.ItemCode ?? invoiceItem.Item?.ItemCode ?? "",
                                    ItemName = mrnItemDetails?.ItemName ?? invoiceItem.Item?.ItemName ?? "",
                                    Quality = mrnItemDetails?.Quality ?? invoiceItem.Quality ?? "",
                                    Colour = mrnItemDetails?.Color ?? invoiceItem.Colour ?? "",
                                    Quantity = invoiceItem.QtyMTS ?? 0,
                                    CreatedDate = DateTime.Now,
                                    CreatedBy = User.Identity?.Name ?? "System"
                                };
                                issuingDetails.Add(issuingDetail);

                                invoiceItem.IssueQty = invoiceItem.QtyMTS?.ToString() ?? "0";
                                invoiceItem.Status = "Issued-InTransit"; // Updated
                                if (!string.IsNullOrEmpty(model.LocationSequenceNumber))
                                    invoiceItem.LocationRefNo = model.LocationSequenceNumber;
                                invoiceItem.UpdatedAt = DateTime.Now;
                                invoiceItem.ModifiedBy = User.Identity?.Name ?? "System";
                                _context.InvoiceItemDetails.Update(invoiceItem);

                                string poNumber = mrnItemDetails?.BuyerPO ?? "";
                                string lotNo = invoiceItem.LotNo ?? "";
                                decimal requestedQty = mrnItemDetails?.RequestLength ?? 0;
                                decimal scannedQty = scannedQuantitiesDict.ContainsKey(itemCode) ? scannedQuantitiesDict[itemCode] : 0;

                                processedRolls.Add(new
                                {
                                    barcode = roll.Barcode,
                                    status = "Processed",
                                    qty = invoiceItem.QtyMTS,
                                    itemCode = mrnItemDetails?.ItemCode ?? invoiceItem.Item?.ItemCode ?? "",
                                    itemName = mrnItemDetails?.ItemName ?? invoiceItem.Item?.ItemName ?? "",
                                    quality = mrnItemDetails?.Quality ?? invoiceItem.Quality ?? "",
                                    colour = mrnItemDetails?.Color ?? invoiceItem.Colour ?? "",
                                    makerRefNo = mrnItemDetails?.MakerRefNo ?? "",
                                    poNumber = poNumber,
                                    lotNo = lotNo,
                                    sequenceNumber = roll.Barcode,
                                    requestedQty = requestedQty,
                                    scannedQty = scannedQty,
                                    rolls = scannedRollsDict.ContainsKey(itemCode) ? scannedRollsDict[itemCode] : new List<RollInfo>()
                                });
                            }
                            else
                            {
                                skippedRolls.Add(new { barcode = roll.Barcode, status = "Not Found", reason = "Roll not found in InvoiceItemDetails" });
                            }
                        }
                    }
                }

                // Nothing was issued (e.g. a repeated Process click on rolls that are
                // already issued): drop the empty transaction instead of keeping it.
                if (issuingDetails.Count == 0)
                {
                    _context.Remove(issuingRecord);
                    await _context.SaveChangesAsync();
                    return Json(new
                    {
                        success = false,
                        message = "No rolls were issued - the scanned rolls are already issued or were not found.",
                        skippedRolls = skippedRolls
                    });
                }

                _context.IssuingDetails.AddRange(issuingDetails);

                // Roll the issued qty into the MRN lines: CurrentReceived = issued so
                // far against this MRN line, BalanceReceived = what is still open.
                if (model.MrnId > 0 && scannedQuantitiesDict.Count > 0)
                {
                    var mrnLines = await _context.MRNDetails.Where(d => d.MRNId == model.MrnId).ToListAsync();
                    foreach (var kvp in scannedQuantitiesDict)
                    {
                        // The screen shows a combined-PO item as one row, so spread the
                        // issued qty over that item's PO lines (each up to its open
                        // balance, in line order); anything beyond the total balance
                        // (over-scan) is recorded on the last line.
                        var itemLines = mrnLines.Where(d => d.ItemCode == kvp.Key).OrderBy(d => d.DetailId).ToList();
                        if (itemLines.Count == 0) continue;
                        var remaining = kvp.Value;
                        foreach (var line in itemLines)
                        {
                            if (remaining <= 0) break;
                            var take = Math.Min(remaining, Math.Max(0, line.BalanceReceived));
                            if (take <= 0) continue;
                            line.CurrentReceived += take;
                            line.BalanceReceived -= take;
                            remaining -= take;
                        }
                        if (remaining > 0)
                            itemLines.Last().CurrentReceived += remaining;
                    }
                }

                using (var transaction = await _context.Database.BeginTransactionAsync())
                {
                    try
                    {
                        await _context.SaveChangesAsync();
                        await transaction.CommitAsync();
                    }
                    catch (DbUpdateException dbEx)
                    {
                        await transaction.RollbackAsync();
                        var errorMessage = "Error saving to database: ";
                        errorMessage += dbEx.InnerException != null ? dbEx.InnerException.Message : dbEx.Message;
                        return Json(new { success = false, message = errorMessage });
                    }
                    catch (Exception ex)
                    {
                        await transaction.RollbackAsync();
                        return Json(new { success = false, message = $"Error: {ex.Message}" });
                    }
                }

                var scannedQuantities = scannedQuantitiesDict.Select(kvp => new
                {
                    ItemCode = kvp.Key,
                    ItemName = mrnItemDetailsDict.ContainsKey(kvp.Key) ? mrnItemDetailsDict[kvp.Key].ItemName : "",
                    Quality = mrnItemDetailsDict.ContainsKey(kvp.Key) ? mrnItemDetailsDict[kvp.Key].Quality : "",
                    Color = mrnItemDetailsDict.ContainsKey(kvp.Key) ? mrnItemDetailsDict[kvp.Key].Color : "",
                    RequestedQty = mrnItemDetailsDict.ContainsKey(kvp.Key) ? mrnItemDetailsDict[kvp.Key].RequestLength : 0,
                    ScannedQty = kvp.Value,
                    Rolls = scannedRollsDict.ContainsKey(kvp.Key) ? scannedRollsDict[kvp.Key] : new List<RollInfo>(),
                    Status = GetScanningStatus(mrnItemDetailsDict.ContainsKey(kvp.Key) ? mrnItemDetailsDict[kvp.Key].RequestLength : 0, kvp.Value)
                }).ToList();

                return Json(new
                {
                    success = true,
                    message = "Items processed successfully!",
                    processedRolls = processedRolls,
                    skippedRolls = skippedRolls,
                    transactionOrderId = transactionOrderId,
                    scannedQuantities = scannedQuantities
                });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = $"Error: {ex.Message}" });
            }
        }

        private string GetScanningStatus(decimal requestedQty, decimal scannedQty)
        {
            if (requestedQty == 0) return "No Request";
            if (scannedQty < requestedQty) return "Under Scanned";
            if (scannedQty == requestedQty) return "Exact";
            return "Over Scanned";
        }

        // POST: Issuing/ProcessSplitFabric
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ProcessSplitFabric([FromBody] SplitFabricModel model)
        {
            try
            {
                if (model == null || model.Entries == null || model.Entries.Count == 0)
                    return Json(new { success = false, message = "No split fabric entries provided" });

                var processedItems = new List<object>();
                var barcodeData = new List<object>();
                // Child barcode entries need their InvoiceItemID (only assigned once
                // SaveChangesAsync runs) so the frontend can mark them Printed the moment
                // the "Print Barcodes" button is clicked, without a separate History action.
                var childBarcodeRefs = new List<(SplitFabricChildBarcode Entry, InvoiceItem Child)>();

                foreach (var entry in model.Entries)
                {
                    if (string.IsNullOrEmpty(entry.Barcode) || entry.SplitQty <= 0)
                        continue;

                    var invoiceItem = await _context.InvoiceItemDetails
                        .Include(ii => ii.Invoice)
                        .ThenInclude(i => i.Supplier)
                        .Include(ii => ii.Invoice)
                        .ThenInclude(i => i.Factory)
                        .Include(ii => ii.Invoice)
                        .ThenInclude(i => i.Buyer)
                        .Include(ii => ii.Item)
                        .FirstOrDefaultAsync(ii => ii.SequenceNumber == entry.Barcode);

                    if (invoiceItem != null)
                    {
                        // What's really left on the roll (same balance rule as
                        // Inventory Status), not raw QtyMTS - an issued roll keeps
                        // its QtyMTS and only records IssueQty.
                        var availQty = FabricBalance(invoiceItem);
                        if (availQty <= 0)
                            return Json(new { success = false, message = $"Barcode {entry.Barcode} has no balance left to split (closed or fully issued)." });
                        if (entry.SplitQty > availQty)
                            return Json(new { success = false, message = $"Split quantity ({entry.SplitQty}) exceeds available quantity ({availQty}) for barcode {entry.Barcode}" });
                        // Splitting the full qty would leave the parent at 0 - pointless
                        // and it corrupts the stock; the parent barcode should be used as-is.
                        if (entry.SplitQty == availQty)
                            return Json(new { success = false, message = $"You cannot split barcode {entry.Barcode} - the split qty ({entry.SplitQty}) is the full available qty. Please use the parent barcode." });

                        // The parent roll KEEPS its barcode: the split-off qty goes to one
                        // new roll (P-n), the parent's QtyMTS drops by that qty, and a fresh
                        // parent label (same barcode, remaining qty) is printed to paste
                        // over the old one, which still shows the original qty.
                        int currentNoCount = invoiceItem.NoCount ?? 0;
                        string childBarcode = $"{entry.Barcode}-{currentNoCount + 1}";
                        var remaining = availQty - entry.SplitQty;
                        var parentQty = invoiceItem.QtyMTS ?? 0;
                        var parentWeight = invoiceItem.NetWeightKG ?? 0;

                        var childInvoiceItem = new InvoiceItem
                        {
                            InvoiceID = invoiceItem.InvoiceID,
                            ItemID = invoiceItem.ItemID,
                            PONumber = invoiceItem.PONumber,
                            RollNumber = invoiceItem.RollNumber,
                            Quality = invoiceItem.Quality,
                            Colour = invoiceItem.Colour,
                            LotNo = invoiceItem.LotNo,
                            QtyMTS = entry.SplitQty,
                            CutWidth = invoiceItem.CutWidth,
                            GSM = invoiceItem.GSM,
                            NetWeightKG = parentQty > 0 ? entry.SplitQty / parentQty * parentWeight : 0,
                            SequenceNumber = childBarcode,
                            Status = "Split",
                            LocationRefNo = invoiceItem.LocationRefNo,
                            Comment = $"Split from parent roll {entry.Barcode}",
                            CreatedBy = User.Identity?.Name ?? "System"
                        };
                        _context.InvoiceItemDetails.Add(childInvoiceItem);

                        // Parent + its split rolls always add up to what was received.
                        invoiceItem.QtyMTS = parentQty - entry.SplitQty;
                        invoiceItem.NetWeightKG = parentWeight - (childInvoiceItem.NetWeightKG ?? 0);
                        // NoCount numbers the split rolls (-1, -2, ...) - it was never
                        // incremented before, so a second split reused "-1".
                        invoiceItem.NoCount = currentNoCount + 1;
                        invoiceItem.UpdatedAt = DateTime.Now;
                        invoiceItem.ModifiedBy = User.Identity?.Name ?? "System";
                        _context.InvoiceItemDetails.Update(invoiceItem);

                        processedItems.Add(new
                        {
                            parentBarcode = entry.Barcode,
                            childBarcode = childBarcode,
                            splitQty = entry.SplitQty,
                            remainingQty = remaining
                        });

                        // Two labels: the parent (same barcode, remaining qty) and the new roll.
                        SplitFabricChildBarcode Label(string barcode, decimal qty, decimal? weight) => new SplitFabricChildBarcode
                        {
                            invoiceNumber = invoiceItem.Invoice?.InvoiceNumber ?? "",
                            impNo = invoiceItem.Invoice?.IMPNo ?? "",
                            factoryCode = invoiceItem.Invoice?.FactoryCode ?? "",
                            supplierName = invoiceItem.Invoice?.Supplier?.SName ?? "",
                            buyerName = invoiceItem.Invoice?.Buyer?.BName ?? "",
                            poNumber = invoiceItem.PONumber ?? "",
                            quality = invoiceItem.Quality ?? "",
                            colour = invoiceItem.Colour ?? "",
                            itemCode = invoiceItem.Item?.ItemCode ?? "",
                            itemName = invoiceItem.Item?.ItemName ?? "",
                            invoiceDate = invoiceItem.Invoice?.InvoiceDate ?? DateTime.Now,
                            sequenceNumber = barcode,
                            rollNumber = invoiceItem.RollNumber ?? "",
                            lotNo = invoiceItem.LotNo ?? "",
                            qtyMTS = qty,
                            cutWidth = invoiceItem.CutWidth,
                            gsm = invoiceItem.GSM,
                            netWeightKG = weight
                        };
                        barcodeData.Add(Label(entry.Barcode, remaining, invoiceItem.NetWeightKG));
                        var childBarcodeEntry = Label(childBarcode, entry.SplitQty, childInvoiceItem.NetWeightKG);
                        barcodeData.Add(childBarcodeEntry);
                        childBarcodeRefs.Add((childBarcodeEntry, childInvoiceItem));
                    }
                }

                using (var transaction = await _context.Database.BeginTransactionAsync())
                {
                    try
                    {
                        await _context.SaveChangesAsync();
                        await transaction.CommitAsync();
                    }
                    catch (DbUpdateException dbEx)
                    {
                        await transaction.RollbackAsync();
                        var errorMessage = "Error saving to database: ";
                        errorMessage += dbEx.InnerException != null ? dbEx.InnerException.Message : dbEx.Message;
                        return Json(new { success = false, message = errorMessage });
                    }
                    catch (Exception ex)
                    {
                        await transaction.RollbackAsync();
                        return Json(new { success = false, message = $"Error: {ex.Message}" });
                    }
                }

                foreach (var (barcodeEntry, child) in childBarcodeRefs)
                    barcodeEntry.id = child.InvoiceItemID;

                return Json(new
                {
                    success = true,
                    message = "Split fabric processed successfully!",
                    processedItems = processedItems,
                    barcodeData = barcodeData
                });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = $"Error: {ex.Message}" });
            }
        }

        // Mutable DTO so each new roll's InvoiceItemID - only assigned once
        // SaveChangesAsync runs - can be backfilled after the transaction commits.
        private class SplitFabricChildBarcode
        {
            public int? id { get; set; }
            public string invoiceNumber { get; set; } = "";
            public string impNo { get; set; } = "";
            public string factoryCode { get; set; } = "";
            public string supplierName { get; set; } = "";
            public string buyerName { get; set; } = "";
            public string poNumber { get; set; } = "";
            public string quality { get; set; } = "";
            public string colour { get; set; } = "";
            public string itemCode { get; set; } = "";
            public string itemName { get; set; } = "";
            public DateTime invoiceDate { get; set; }
            public string sequenceNumber { get; set; } = "";
            public string rollNumber { get; set; } = "";
            public string lotNo { get; set; } = "";
            public decimal? qtyMTS { get; set; }
            public decimal? cutWidth { get; set; }
            public int? gsm { get; set; }
            public decimal? netWeightKG { get; set; }
        }

        // Fabric roll balance - same rule as Inventory Status:
        // QtyMTS - IssueQty + ReturnQty (IssueQty / ReturnQty are nvarchar).
        private static decimal FabricBalance(InvoiceItem roll) =>
            (roll.QtyMTS ?? 0) - ParseAccessoryQty((roll.IssueQty ?? "").Replace(",", "")) + ParseAccessoryQty((roll.ReturnQty ?? "").Replace(",", ""));

        // ==================================================================
        // SPLIT ACCESSORIES (Split button -> Accessories option)
        //
        // Mirrors ProcessSplitFabric above: scanning an accessory Ref No
        // (AccessoriesDetails.SequenceNumber, aka "R Number") and splitting
        // off a quantity creates a new child detail row ("parent-1",
        // "parent-2", ...) and reduces the parent's available quantity,
        // exactly like a fabric roll split creates a child barcode.
        // ==================================================================

        private static decimal ParseAccessoryQty(string s) =>
            decimal.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out var v) ? v : 0m;

        // AccessoriesDetails.UpdateQty / IssuQty are nvarchar(50), not numeric
        // (see AccessoriesDetail model) - available qty is UpdateQty (falling
        // back to the originally received Qty) minus whatever's been issued.
        private static decimal GetAccessoryAvailableQty(AccessoriesDetail detail)
        {
            // 0 means no correction was recorded (not "counted zero"), so
            // fall back to the originally received Qty - EXCEPT on a split
            // parent (NoCount > 0): Split stores the parent's remaining qty in
            // UpdateQty, so 0 there means everything was split off. Falling
            // back to Qty let a fully split barcode be split / issued again.
            var updateQty = ParseAccessoryQty(detail.UpdateQty);
            var baseQty = updateQty > 0 || (detail.NoCount ?? 0) > 0 ? updateQty : detail.Qty;
            var issuQty = ParseAccessoryQty(detail.IssuQty);
            return baseQty - issuQty;
        }

        // Table is created on first use rather than through EF migrations -
        // this app manages new feature tables that way (see EnsureSchema in
        // AccessoriesIssuingRepository for the same pattern).
        private async Task EnsureAccessorySplitHistoryTable()
        {
            await _context.Database.ExecuteSqlRawAsync(@"
                IF OBJECT_ID('dbo.AccessoriesSplitHistory', 'U') IS NULL
                BEGIN
                    CREATE TABLE dbo.AccessoriesSplitHistory (
                        Id INT IDENTITY(1,1) PRIMARY KEY,
                        ParentRNumber NVARCHAR(50) NOT NULL,
                        ChildRNumber NVARCHAR(50) NOT NULL,
                        ItemCode NVARCHAR(50) NULL,
                        ItemName NVARCHAR(200) NULL,
                        ColorName NVARCHAR(100) NULL,
                        SizeCode NVARCHAR(50) NULL,
                        SplitQty DECIMAL(18,2) NOT NULL,
                        RemainingQty DECIMAL(18,2) NOT NULL,
                        SplitBy NVARCHAR(100) NULL,
                        SplitDate DATETIME2 NOT NULL DEFAULT GETDATE(),
                        Printed BIT NOT NULL DEFAULT 0,
                        PrintedOn DATETIME2 NULL,
                        PrintedBy NVARCHAR(100) NULL
                    );
                END;

                IF OBJECT_ID('dbo.AccessoriesSplitHistory', 'U') IS NOT NULL AND COL_LENGTH('dbo.AccessoriesSplitHistory', 'Printed') IS NULL
                BEGIN
                    ALTER TABLE dbo.AccessoriesSplitHistory ADD Printed BIT NOT NULL CONSTRAINT DF_AccessoriesSplitHistory_Printed DEFAULT 0;
                    ALTER TABLE dbo.AccessoriesSplitHistory DROP CONSTRAINT DF_AccessoriesSplitHistory_Printed;
                END;

                IF OBJECT_ID('dbo.AccessoriesSplitHistory', 'U') IS NOT NULL AND COL_LENGTH('dbo.AccessoriesSplitHistory', 'PrintedOn') IS NULL
                BEGIN
                    ALTER TABLE dbo.AccessoriesSplitHistory ADD PrintedOn DATETIME2 NULL;
                END;

                IF OBJECT_ID('dbo.AccessoriesSplitHistory', 'U') IS NOT NULL AND COL_LENGTH('dbo.AccessoriesSplitHistory', 'PrintedBy') IS NULL
                BEGIN
                    ALTER TABLE dbo.AccessoriesSplitHistory ADD PrintedBy NVARCHAR(100) NULL;
                END;

                -- Header/invoice fields needed to reprint a damaged label later from
                -- History with the same barcode layout used at split time.
                IF OBJECT_ID('dbo.AccessoriesSplitHistory', 'U') IS NOT NULL AND COL_LENGTH('dbo.AccessoriesSplitHistory', 'PONumber') IS NULL
                BEGIN
                    ALTER TABLE dbo.AccessoriesSplitHistory ADD PONumber NVARCHAR(50) NULL;
                END;

                IF OBJECT_ID('dbo.AccessoriesSplitHistory', 'U') IS NOT NULL AND COL_LENGTH('dbo.AccessoriesSplitHistory', 'BatchNo') IS NULL
                BEGIN
                    ALTER TABLE dbo.AccessoriesSplitHistory ADD BatchNo NVARCHAR(50) NULL;
                END;

                IF OBJECT_ID('dbo.AccessoriesSplitHistory', 'U') IS NOT NULL AND COL_LENGTH('dbo.AccessoriesSplitHistory', 'ContainerNo') IS NULL
                BEGIN
                    ALTER TABLE dbo.AccessoriesSplitHistory ADD ContainerNo NVARCHAR(50) NULL;
                END;

                IF OBJECT_ID('dbo.AccessoriesSplitHistory', 'U') IS NOT NULL AND COL_LENGTH('dbo.AccessoriesSplitHistory', 'UOM') IS NULL
                BEGIN
                    ALTER TABLE dbo.AccessoriesSplitHistory ADD UOM NVARCHAR(20) NULL;
                END;

                IF OBJECT_ID('dbo.AccessoriesSplitHistory', 'U') IS NOT NULL AND COL_LENGTH('dbo.AccessoriesSplitHistory', 'InvoiceNumber') IS NULL
                BEGIN
                    ALTER TABLE dbo.AccessoriesSplitHistory ADD InvoiceNumber NVARCHAR(50) NULL;
                END;

                IF OBJECT_ID('dbo.AccessoriesSplitHistory', 'U') IS NOT NULL AND COL_LENGTH('dbo.AccessoriesSplitHistory', 'ImpNo') IS NULL
                BEGIN
                    ALTER TABLE dbo.AccessoriesSplitHistory ADD ImpNo NVARCHAR(50) NULL;
                END;

                IF OBJECT_ID('dbo.AccessoriesSplitHistory', 'U') IS NOT NULL AND COL_LENGTH('dbo.AccessoriesSplitHistory', 'InvoiceDate') IS NULL
                BEGIN
                    ALTER TABLE dbo.AccessoriesSplitHistory ADD InvoiceDate NVARCHAR(20) NULL;
                END;

                IF OBJECT_ID('dbo.AccessoriesSplitHistory', 'U') IS NOT NULL AND COL_LENGTH('dbo.AccessoriesSplitHistory', 'FactoryCode') IS NULL
                BEGIN
                    ALTER TABLE dbo.AccessoriesSplitHistory ADD FactoryCode NVARCHAR(20) NULL;
                END;

                IF OBJECT_ID('dbo.AccessoriesSplitHistory', 'U') IS NOT NULL AND COL_LENGTH('dbo.AccessoriesSplitHistory', 'SupplierName') IS NULL
                BEGIN
                    ALTER TABLE dbo.AccessoriesSplitHistory ADD SupplierName NVARCHAR(200) NULL;
                END;

                IF OBJECT_ID('dbo.AccessoriesSplitHistory', 'U') IS NOT NULL AND COL_LENGTH('dbo.AccessoriesSplitHistory', 'BuyerName') IS NULL
                BEGIN
                    ALTER TABLE dbo.AccessoriesSplitHistory ADD BuyerName NVARCHAR(200) NULL;
                END;");
        }

        // Same idempotent pattern as EnsureAccessorySplitHistoryTable, but for the
        // Printed/PrintedOn/PrintedBy columns on the existing InvoiceItemDetails
        // table (fabric split children live there - see ProcessSplitFabric).
        private async Task EnsureFabricPrintTrackingColumns()
        {
            await _context.Database.ExecuteSqlRawAsync(@"
                IF COL_LENGTH('dbo.InvoiceItemDetails', 'Printed') IS NULL
                BEGIN
                    ALTER TABLE dbo.InvoiceItemDetails ADD Printed BIT NOT NULL CONSTRAINT DF_InvoiceItemDetails_Printed DEFAULT 0;
                    ALTER TABLE dbo.InvoiceItemDetails DROP CONSTRAINT DF_InvoiceItemDetails_Printed;
                END;

                IF COL_LENGTH('dbo.InvoiceItemDetails', 'PrintedOn') IS NULL
                BEGIN
                    ALTER TABLE dbo.InvoiceItemDetails ADD PrintedOn DATETIME2 NULL;
                END;

                IF COL_LENGTH('dbo.InvoiceItemDetails', 'PrintedBy') IS NULL
                BEGIN
                    ALTER TABLE dbo.InvoiceItemDetails ADD PrintedBy NVARCHAR(100) NULL;
                END;");
        }

        // GET: Issuing/GetAccessoryRefDetails?rNumber=ACC...
        [HttpGet]
        public async Task<IActionResult> GetAccessoryRefDetails(string rNumber)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(rNumber))
                    return Json(new { success = false, message = "Ref No is required" });

                var detail = await _context.AccessoriesDetails
                    .Include(d => d.Color)
                    .Include(d => d.Size)
                    .Where(d => d.SequenceNumber == rNumber.Trim())
                    .OrderByDescending(d => d.Id)
                    .FirstOrDefaultAsync();

                if (detail == null)
                    return Json(new { success = false, message = $"Ref No '{rNumber}' not found." });

                return Json(new
                {
                    success = true,
                    data = new
                    {
                        rNumber = detail.SequenceNumber,
                        itemCode = detail.ItemCode ?? "",
                        itemName = detail.ItemName ?? "",
                        colorName = detail.Color?.ColorName ?? "",
                        sizeCode = detail.Size?.SizeCode ?? "",
                        uom = detail.UOM ?? "",
                        availQty = GetAccessoryAvailableQty(detail)
                    }
                });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = $"Error: {ex.Message}" });
            }
        }

        // POST: Issuing/ProcessSplitAccessories
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ProcessSplitAccessories([FromBody] SplitAccessoriesModel model)
        {
            try
            {
                if (model == null || model.Entries == null || model.Entries.Count == 0)
                    return Json(new { success = false, message = "No split accessory entries provided" });

                await EnsureAccessorySplitHistoryTable();

                var processedItems = new List<object>();
                var barcodeData = new List<object>();
                var currentUser = User?.Identity?.Name ?? "System";

                // Supplier/buyer names aren't on AccessoriesHeader (only their codes are),
                // so look them up like AccessoriesController does for the invoice barcode
                // screen. Cached per code since several split entries can share a header.
                var supplierNameCache = new Dictionary<string, string>();
                var buyerNameCache = new Dictionary<string, string>();

                // Child barcode entries need their AccessoriesSplitHistory Id (only assigned
                // once SaveChangesAsync runs) so the frontend can mark them Printed the moment
                // the "Print" button is clicked, without a separate History action.
                var childBarcodeRefs = new List<(SplitAccessoryChildBarcode Entry, AccessoriesSplitHistory History)>();

                foreach (var entry in model.Entries)
                {
                    if (string.IsNullOrWhiteSpace(entry.RNumber) || entry.SplitQty <= 0)
                        continue;

                    var parent = await _context.AccessoriesDetails
                        .Include(d => d.Color)
                        .Include(d => d.Size)
                        .Include(d => d.Header)
                        .Where(d => d.SequenceNumber == entry.RNumber.Trim())
                        .OrderByDescending(d => d.Id)
                        .FirstOrDefaultAsync();

                    if (parent == null)
                        return Json(new { success = false, message = $"Ref No '{entry.RNumber}' not found." });

                    var availQty = GetAccessoryAvailableQty(parent);
                    if (entry.SplitQty > availQty)
                        return Json(new { success = false, message = $"Split quantity ({entry.SplitQty}) exceeds available quantity ({availQty}) for Ref No {entry.RNumber}" });
                    // Splitting the full qty would leave the parent's UpdateQty at 0 -
                    // the parent barcode should be used as-is instead.
                    if (entry.SplitQty == availQty)
                        return Json(new { success = false, message = $"You cannot split Ref No {entry.RNumber} - the split qty ({entry.SplitQty}) is the full available qty. Please use the parent barcode." });

                    // The parent KEEPS its Ref No: the split-off qty goes to one new
                    // child (P-n), the parent's Update Qty drops to what's left, and a
                    // fresh parent label (same Ref No, new qty) is printed to paste over
                    // the old one, which still shows the original qty.
                    int currentNoCount = parent.NoCount ?? 0;
                    string childRNumber = $"{parent.SequenceNumber}-{currentNoCount + 1}";
                    var remaining = availQty - entry.SplitQty;

                    // A new child is like a freshly received barcode: its qty is Qty,
                    // and Update Qty stays empty until someone recounts it (Barcode
                    // Mismatch) - an empty Update Qty falls back to Qty.
                    _context.AccessoriesDetails.Add(new AccessoriesDetail
                    {
                        HeaderId = parent.HeaderId,
                        PONumber = parent.PONumber,
                        BatchNo = parent.BatchNo,
                        ContainerNo = parent.ContainerNo,
                        ColorId = parent.ColorId,
                        SizeId = parent.SizeId,
                        ContainerId = parent.ContainerId,
                        ItemCode = parent.ItemCode,
                        ItemName = parent.ItemName,
                        UOM = parent.UOM,
                        Qty = entry.SplitQty,
                        SequenceNumber = childRNumber,
                        LocationRefNo = parent.LocationRefNo,
                        LocationCode = parent.LocationCode,
                        UpdateQty = null,
                        IssuQty = "0",
                        ModifiedBy = currentUser,
                        LastUpdated = DateTime.Now
                    });

                    // UpdateQty is the parent's BASE qty - every screen takes IssuQty
                    // off it to get the balance. So store base - split, NOT
                    // (base - issued) - split: that would take the already-issued qty
                    // off twice for a barcode issued before it was split.
                    var parentUpdateQty = ParseAccessoryQty(parent.UpdateQty);
                    var parentBaseQty = parentUpdateQty > 0 || (parent.NoCount ?? 0) > 0 ? parentUpdateQty : parent.Qty;
                    parent.UpdateQty = (parentBaseQty - entry.SplitQty).ToString(CultureInfo.InvariantCulture);
                    parent.NoCount = currentNoCount + 1;
                    parent.ModifiedBy = currentUser;
                    parent.LastUpdated = DateTime.Now;
                    _context.AccessoriesDetails.Update(parent);

                    var splitHistory = new AccessoriesSplitHistory
                    {
                        ParentRNumber = parent.SequenceNumber,
                        ChildRNumber = childRNumber,
                        ItemCode = parent.ItemCode,
                        ItemName = parent.ItemName,
                        ColorName = parent.Color?.ColorName,
                        SizeCode = parent.Size?.SizeCode,
                        SplitQty = entry.SplitQty,
                        RemainingQty = remaining,
                        SplitBy = currentUser,
                        SplitDate = DateTime.Now,
                        PONumber = parent.PONumber,
                        BatchNo = parent.BatchNo,
                        ContainerNo = parent.ContainerNo,
                        UOM = parent.UOM
                    };
                    _context.AccessoriesSplitHistory.Add(splitHistory);

                    processedItems.Add(new
                    {
                        parentRNumber = parent.SequenceNumber,
                        childRNumber = childRNumber,
                        splitQty = entry.SplitQty,
                        remainingQty = remaining
                    });

                    // Same header fields (invoice/supplier/factory/buyer) shown on the
                    // Accessories invoice screen's barcode, so split barcodes look identical.
                    var header = parent.Header;
                    string invoiceNumber = header?.InvoiceNumber ?? "";
                    string invoiceDate = header?.InvoiceDate.ToString("dd-MM-yyyy") ?? "";
                    string factoryCode = header?.FactoryCode ?? "";
                    string impNo = header?.ImpNo ?? "";

                    string supplierName = "";
                    if (!string.IsNullOrEmpty(header?.SupplierCode))
                    {
                        if (!supplierNameCache.TryGetValue(header.SupplierCode, out supplierName))
                        {
                            var supplier = await _context.Supplier.FirstOrDefaultAsync(s => s.SCode == header.SupplierCode);
                            supplierName = supplier?.SName ?? header.SupplierCode;
                            supplierNameCache[header.SupplierCode] = supplierName;
                        }
                    }

                    string buyerName = "";
                    if (!string.IsNullOrEmpty(header?.BuyerCode))
                    {
                        if (!buyerNameCache.TryGetValue(header.BuyerCode, out buyerName))
                        {
                            var buyer = await _context.Buyer.FirstOrDefaultAsync(b => b.BCode == header.BuyerCode);
                            buyerName = buyer?.BName ?? header.BuyerCode;
                            buyerNameCache[header.BuyerCode] = buyerName;
                        }
                    }

                    splitHistory.InvoiceNumber = invoiceNumber;
                    splitHistory.ImpNo = impNo;
                    splitHistory.InvoiceDate = invoiceDate;
                    splitHistory.FactoryCode = factoryCode;
                    splitHistory.SupplierName = supplierName;
                    splitHistory.BuyerName = buyerName;

                    // Two labels: the parent (same Ref No, updated remaining qty) to
                    // paste over its old label, and the new child.
                    SplitAccessoryChildBarcode Label(string rNumber, decimal qty) => new SplitAccessoryChildBarcode
                    {
                        itemCode = parent.ItemCode ?? "",
                        itemName = parent.ItemName ?? "",
                        colorName = parent.Color?.ColorName ?? "",
                        sizeName = parent.Size?.SizeCode ?? "",
                        poNumber = parent.PONumber ?? "",
                        batchNo = parent.BatchNo ?? "",
                        containerNo = parent.ContainerNo ?? "",
                        sequenceNumber = rNumber,
                        qty = qty,
                        uom = parent.UOM ?? "",
                        invoiceNumber = invoiceNumber,
                        invoiceDate = invoiceDate,
                        impNo = impNo,
                        factoryCode = factoryCode,
                        supplierName = supplierName,
                        buyerName = buyerName
                    };
                    barcodeData.Add(Label(parent.SequenceNumber, remaining));
                    var childBarcodeEntry = Label(childRNumber, entry.SplitQty);
                    barcodeData.Add(childBarcodeEntry);
                    childBarcodeRefs.Add((childBarcodeEntry, splitHistory));
                }

                using (var transaction = await _context.Database.BeginTransactionAsync())
                {
                    try
                    {
                        await _context.SaveChangesAsync();
                        await transaction.CommitAsync();
                    }
                    catch (DbUpdateException dbEx)
                    {
                        await transaction.RollbackAsync();
                        var errorMessage = "Error saving to database: ";
                        errorMessage += dbEx.InnerException != null ? dbEx.InnerException.Message : dbEx.Message;
                        return Json(new { success = false, message = errorMessage });
                    }
                    catch (Exception ex)
                    {
                        await transaction.RollbackAsync();
                        return Json(new { success = false, message = $"Error: {ex.Message}" });
                    }
                }

                foreach (var (barcodeEntry, history) in childBarcodeRefs)
                    barcodeEntry.id = history.Id;

                return Json(new
                {
                    success = true,
                    message = "Split accessories processed successfully!",
                    processedItems = processedItems,
                    barcodeData = barcodeData
                });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = $"Error: {ex.Message}" });
            }
        }

        // Mutable DTO (unlike the anonymous types used for the parent barcode entry
        // above) so the child's AccessoriesSplitHistory Id - only assigned once
        // SaveChangesAsync runs - can be backfilled after the transaction commits.
        private class SplitAccessoryChildBarcode
        {
            public int? id { get; set; }
            public string impNo { get; set; } = "";
            public string itemCode { get; set; } = "";
            public string itemName { get; set; } = "";
            public string? colorName { get; set; }
            public string? sizeName { get; set; }
            public string poNumber { get; set; } = "";
            public string batchNo { get; set; } = "";
            public string containerNo { get; set; } = "";
            public string sequenceNumber { get; set; } = "";
            public decimal qty { get; set; }
            public string uom { get; set; } = "";
            public string invoiceNumber { get; set; } = "";
            public string invoiceDate { get; set; } = "";
            public string factoryCode { get; set; } = "";
            public string supplierName { get; set; } = "";
            public string buyerName { get; set; } = "";
        }

        // GET: Issuing/GetAccessorySplitHistory?from=...&to=...&parentRNumber=...
        [HttpGet]
        public async Task<IActionResult> GetAccessorySplitHistory(DateTime? from = null, DateTime? to = null, string parentRNumber = null)
        {
            try
            {
                await EnsureAccessorySplitHistoryTable();

                var query = _context.AccessoriesSplitHistory.AsQueryable();

                if (!string.IsNullOrWhiteSpace(parentRNumber))
                {
                    var parentRef = parentRNumber.Trim();
                    query = query.Where(h => h.ParentRNumber == parentRef);
                }

                // Normalize to whole-day bounds so a date-only "To" (e.g. from a <input type=date>)
                // still includes records created later that same day.
                if (from.HasValue)
                    query = query.Where(h => h.SplitDate >= from.Value.Date);
                if (to.HasValue)
                    query = query.Where(h => h.SplitDate <= to.Value.Date.AddDays(1).AddTicks(-1));

                var rows = await query
                    .OrderByDescending(h => h.Id)
                    .Take(500)
                    .ToListAsync();

                // The Split History reprint needs the parent row's CURRENT remaining
                // quantity (it changes with every split / issue), so look parents up live.
                var parentRefs = rows.Select(h => h.ParentRNumber).Where(r => !string.IsNullOrEmpty(r)).Distinct().ToList();
                var parentDetails = await _context.AccessoriesDetails
                    .Where(d => parentRefs.Contains(d.SequenceNumber))
                    .ToListAsync();
                var parentQtyByRef = parentDetails
                    .GroupBy(d => d.SequenceNumber)
                    .ToDictionary(g => g.Key, g => GetAccessoryAvailableQty(g.OrderByDescending(x => x.Id).First()));

                return Json(new
                {
                    success = true,
                    data = rows.Select(h => new
                    {
                        id = h.Id,
                        splitDate = h.SplitDate,
                        parentRNumber = h.ParentRNumber,
                        parentQty = (!string.IsNullOrEmpty(h.ParentRNumber) && parentQtyByRef.TryGetValue(h.ParentRNumber, out var pq)) ? pq : h.RemainingQty,
                        childRNumber = h.ChildRNumber,
                        itemCode = h.ItemCode,
                        itemName = h.ItemName,
                        colorName = h.ColorName,
                        sizeCode = h.SizeCode,
                        splitQty = h.SplitQty,
                        remainingQty = h.RemainingQty,
                        splitBy = h.SplitBy,
                        printed = h.Printed,
                        printedOn = h.PrintedOn,
                        printedBy = h.PrintedBy,
                        // Fields needed to reprint the same barcode label used at split time.
                        poNumber = h.PONumber,
                        batchNo = h.BatchNo,
                        containerNo = h.ContainerNo,
                        uom = h.UOM,
                        invoiceNumber = h.InvoiceNumber,
                        impNo = h.ImpNo,
                        invoiceDate = h.InvoiceDate,
                        factoryCode = h.FactoryCode,
                        supplierName = h.SupplierName,
                        buyerName = h.BuyerName
                    })
                });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = $"Error: {ex.Message}" });
            }
        }

        // POST: Issuing/MarkAccessorySplitPrinted
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> MarkAccessorySplitPrinted([FromBody] List<int> ids)
        {
            try
            {
                if (ids == null || ids.Count == 0)
                    return Json(new { success = false, message = "No rows specified." });

                await EnsureAccessorySplitHistoryTable();

                var rows = await _context.AccessoriesSplitHistory
                    .Where(h => ids.Contains(h.Id))
                    .ToListAsync();

                foreach (var row in rows)
                {
                    row.Printed = true;
                    row.PrintedOn = DateTime.Now;
                    row.PrintedBy = User?.Identity?.Name ?? "System";
                }

                await _context.SaveChangesAsync();
                return Json(new { success = true, updated = rows.Count });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = $"Error: {ex.Message}" });
            }
        }

        // GET: Issuing/GetFabricSplitHistory?from=...&to=...
        // Fabric split children are stored as ordinary InvoiceItemDetails rows
        // (Status == "Split", Comment records the parent barcode) - see
        // ProcessSplitFabric above - so this reads that instead of a separate table.
        [HttpGet]
        public async Task<IActionResult> GetFabricSplitHistory(DateTime? from = null, DateTime? to = null)
        {
            var factoryCode = User.FindFirst("FactoryCode")?.Value;
            if (string.IsNullOrEmpty(factoryCode))
                return Json(new { success = false, message = "Session expired. Please login again." });

            try
            {
                await EnsureFabricPrintTrackingColumns();

                var query = _context.InvoiceItemDetails
                    .Include(i => i.Invoice).ThenInclude(inv => inv.Supplier)
                    .Include(i => i.Invoice).ThenInclude(inv => inv.Buyer)
                    .Include(i => i.Item)
                    // Matched on the Comment, not Status - an issued split roll's Status
                    // changes, but it must stay in the history.
                    .Where(i => (i.Status == "Split" || i.Comment.StartsWith("Split from parent roll ")) && i.Invoice.FactoryCode == factoryCode);

                // Normalize to whole-day bounds so a date-only "To" (e.g. from a <input type=date>)
                // still includes records created later that same day.
                if (from.HasValue)
                    query = query.Where(i => i.CreatedAt >= from.Value.Date);
                if (to.HasValue)
                    query = query.Where(i => i.CreatedAt <= to.Value.Date.AddDays(1).AddTicks(-1));

                var rows = await query
                    .OrderByDescending(i => i.InvoiceItemID)
                    .Take(500)
                    .ToListAsync();

                const string parentPrefix = "Split from parent roll ";

                // The Split History reprint needs the parent roll's CURRENT remaining
                // quantity (it changes with every split), so look the parents up live.
                var parentBarcodes = rows
                    .Where(i => i.Comment != null && i.Comment.StartsWith(parentPrefix))
                    .Select(i => i.Comment.Substring(parentPrefix.Length))
                    .Distinct()
                    .ToList();

                var parentQtyByBarcode = await _context.InvoiceItemDetails
                    .Where(p => parentBarcodes.Contains(p.SequenceNumber))
                    .Select(p => new { p.SequenceNumber, p.QtyMTS })
                    .ToDictionaryAsync(p => p.SequenceNumber, p => p.QtyMTS);

                return Json(new
                {
                    success = true,
                    data = rows.Select(i =>
                    {
                        string parentBarcode = (i.Comment != null && i.Comment.StartsWith(parentPrefix))
                            ? i.Comment.Substring(parentPrefix.Length) : "";
                        return new
                    {
                        id = i.InvoiceItemID,
                        splitDate = i.CreatedAt,
                        parentBarcode,
                        parentQtyMTS = (parentBarcode != "" && parentQtyByBarcode.TryGetValue(parentBarcode, out var pq)) ? pq : (decimal?)null,
                        childBarcode = i.SequenceNumber,
                        itemCode = i.Item != null ? i.Item.ItemCode : "",
                        itemName = i.Item != null ? i.Item.ItemName : "",
                        qtyMTS = i.QtyMTS,
                        splitBy = i.CreatedBy,
                        printed = i.Printed,
                        printedOn = i.PrintedOn,
                        printedBy = i.PrintedBy,
                        // Fields needed to re-render the same barcode label used at split time.
                        invoiceNumber = i.Invoice != null ? i.Invoice.InvoiceNumber : "",
                        impNo = i.Invoice != null ? i.Invoice.IMPNo : "",
                        factoryCode = i.Invoice != null ? i.Invoice.FactoryCode : "",
                        supplierName = i.Invoice != null && i.Invoice.Supplier != null ? i.Invoice.Supplier.SName : "",
                        buyerName = i.Invoice != null && i.Invoice.Buyer != null ? i.Invoice.Buyer.BName : "",
                        poNumber = i.PONumber,
                        quality = i.Quality,
                        colour = i.Colour,
                        invoiceDate = i.Invoice != null ? i.Invoice.InvoiceDate : DateTime.Now,
                        rollNumber = i.RollNumber,
                        lotNo = i.LotNo,
                        cutWidth = i.CutWidth,
                        gsm = i.GSM,
                        netWeightKG = i.NetWeightKG
                    };
                    })
                });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = $"Error: {ex.Message}" });
            }
        }

        // POST: Issuing/MarkFabricSplitPrinted
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> MarkFabricSplitPrinted([FromBody] List<int> ids)
        {
            var factoryCode = User.FindFirst("FactoryCode")?.Value;
            if (string.IsNullOrEmpty(factoryCode))
                return Json(new { success = false, message = "Session expired. Please login again." });

            try
            {
                if (ids == null || ids.Count == 0)
                    return Json(new { success = false, message = "No rows specified." });

                await EnsureFabricPrintTrackingColumns();

                var rows = await _context.InvoiceItemDetails
                    .Include(i => i.Invoice)
                    .Where(i => ids.Contains(i.InvoiceItemID) && i.Invoice.FactoryCode == factoryCode)
                    .ToListAsync();

                foreach (var row in rows)
                {
                    row.Printed = true;
                    row.PrintedOn = DateTime.Now;
                    row.PrintedBy = User?.Identity?.Name ?? "System";
                }

                await _context.SaveChangesAsync();
                return Json(new { success = true, updated = rows.Count });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = $"Error: {ex.Message}" });
            }
        }

        // GET: Issuing/GetInterFactoryHistory - every inter-factory fabric transfer
        // (MRN issue, Bulk transfer, Manual transfer) with section / factory / date filters.
        [HttpGet]
        public async Task<IActionResult> GetInterFactoryHistory(string section, string fromFactoryCode, string toFactoryCode, DateTime? fromDate, DateTime? toDate, string search)
        {
            try
            {
                var factoryNames = await _context.Factory.ToDictionaryAsync(x => x.FactoryCode, x => x.FactoryName);
                string Name(string code) => code != null && factoryNames.TryGetValue(code, out var n) ? n : code ?? "";
                var rows = new List<InterFactoryHistoryRow>();
                var s = search?.Trim();

                if (section != "manual")
                {
                    var q = _context.Issuing.Where(i => i.ToFactoryCode != "0" && i.ToFactoryCode != null);
                    if (!string.IsNullOrEmpty(fromFactoryCode)) q = q.Where(i => i.FromFactoryCode == fromFactoryCode);
                    if (!string.IsNullOrEmpty(toFactoryCode)) q = q.Where(i => i.ToFactoryCode == toFactoryCode);
                    if (fromDate.HasValue) q = q.Where(i => i.TransactionDate >= fromDate.Value.Date);
                    if (toDate.HasValue) q = q.Where(i => i.TransactionDate < toDate.Value.Date.AddDays(1));
                    if (!string.IsNullOrEmpty(s)) q = q.Where(i => i.TransactionOrderId.Contains(s));
                    if (section == "bulk") q = q.Where(i => i.Remarks != null && i.Remarks.StartsWith("Bulk transfer"));
                    else if (section == "mrn") q = q.Where(i => i.Remarks == null || !i.Remarks.StartsWith("Bulk transfer"));

                    var issued = await q.OrderByDescending(i => i.TransactionDate).Take(500)
                        .Select(i => new
                        {
                            i.Id, i.TransactionOrderId, i.TransactionDate, i.FromFactoryCode, i.ToFactoryCode, i.Remarks, i.CreatedBy,
                            Rolls = _context.IssuingDetails.Count(d => d.IssuingId == i.Id),
                            Qty = _context.IssuingDetails.Where(d => d.IssuingId == i.Id).Sum(d => (decimal?)d.Quantity) ?? 0
                        }).ToListAsync();
                    rows.AddRange(issued.Select(i => new InterFactoryHistoryRow
                    {
                        Section = i.Remarks != null && i.Remarks.StartsWith("Bulk transfer") ? "Bulk" : "MRN",
                        Id = i.Id, No = i.TransactionOrderId, Date = i.TransactionDate,
                        FromFactory = Name(i.FromFactoryCode), ToFactory = Name(i.ToFactoryCode),
                        Rolls = i.Rolls, Qty = i.Qty, CreatedBy = i.CreatedBy
                    }));
                }

                if (string.IsNullOrEmpty(section) || section == "manual")
                {
                    var q = _context.ManualTransfers.AsQueryable();
                    if (!string.IsNullOrEmpty(fromFactoryCode)) q = q.Where(m => m.FromFactoryCode == fromFactoryCode);
                    if (!string.IsNullOrEmpty(toFactoryCode)) q = q.Where(m => m.ToFactoryCode == toFactoryCode);
                    if (fromDate.HasValue) q = q.Where(m => m.TransferDate >= fromDate.Value.Date);
                    if (toDate.HasValue) q = q.Where(m => m.TransferDate < toDate.Value.Date.AddDays(1));
                    if (!string.IsNullOrEmpty(s)) q = q.Where(m => m.ManualTransferNo.Contains(s));

                    var manual = await q.OrderByDescending(m => m.TransferDate).Take(500).ToListAsync();
                    rows.AddRange(manual.Select(m => new InterFactoryHistoryRow
                    {
                        Section = "Manual", Id = m.ManualTransferId, No = m.ManualTransferNo, Date = m.TransferDate,
                        FromFactory = Name(m.FromFactoryCode), ToFactory = Name(m.ToFactoryCode),
                        Rolls = m.TotalRolls, Qty = m.TotalQty, CreatedBy = m.CreatedBy
                    }));
                }

                return Json(new { success = true, data = rows.OrderByDescending(r => r.Date).Take(500).ToList() });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = $"Error: {ex.Message}" });
            }
        }

        // GET: Issuing/GetManualTransferDetails
        [HttpGet]
        public async Task<IActionResult> GetManualTransferDetails(int id)
        {
            try
            {
                var rows = await _context.ManualTransferDetails
                    .Where(d => d.ManualTransferId == id)
                    .Select(d => new { d.PO, d.ItemCode, d.Description, d.UOM, d.Qty, d.NumberOfRolls })
                    .ToListAsync();
                return Json(new { success = true, data = rows });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = $"Error: {ex.Message}" });
            }
        }

        // GET: Issuing/GetIssuingDetails
        [HttpGet]
        public async Task<IActionResult> GetIssuingDetails(int issuingId)
        {
            try
            {
                var issuingDetails = await _context.IssuingDetails
                    .Where(d => d.IssuingId == issuingId)
                    .ToListAsync();
                return Json(new { success = true, data = issuingDetails });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = $"Error: {ex.Message}" });
            }
        }

        // GET: Issuing/GetDispatchNoteData - rebuilds the Dispatch Note (gate pass) of a past issue
        [HttpGet]
        public async Task<IActionResult> GetDispatchNoteData(int issuingId)
        {
            try
            {
                // No Include of ToWarehouse: inter-factory records store "0" there, and the
                // required navigation would turn the Include into an inner join that drops them.
                var issuing = await _context.Issuing.FirstOrDefaultAsync(i => i.Id == issuingId);
                if (issuing == null)
                    return Json(new { success = false, message = "Issuing record not found" });

                var fromFactoryName = (await _context.Factory.FirstOrDefaultAsync(f => f.FactoryCode == issuing.FromFactoryCode))?.FactoryName;
                var toFactoryName = string.IsNullOrEmpty(issuing.ToFactoryCode) || issuing.ToFactoryCode == "0"
                    ? null
                    : (await _context.Factory.FirstOrDefaultAsync(f => f.FactoryCode == issuing.ToFactoryCode))?.FactoryName;
                var toWarehouseName = (await _context.WareHouse.FirstOrDefaultAsync(w => w.WareHouseCode == issuing.ToWarehouseCode))?.WareHouseName;

                var details = await _context.IssuingDetails
                    .Where(d => d.IssuingId == issuingId)
                    .ToListAsync();

                var barcodes = details.Select(d => d.RollBarcode).Distinct().ToList();
                var invoiceRolls = await _context.InvoiceItemDetails
                    .Where(ii => barcodes.Contains(ii.SequenceNumber))
                    .Select(ii => new { ii.SequenceNumber, ii.PONumber, ii.LotNo })
                    .ToListAsync();
                var invoiceByBarcode = invoiceRolls
                    .GroupBy(x => x.SequenceNumber)
                    .ToDictionary(g => g.Key, g => g.First());

                bool interFactory = !string.IsNullOrEmpty(issuing.ToFactoryCode) && issuing.ToFactoryCode != "0";
                var rolls = details.Select(d =>
                {
                    invoiceByBarcode.TryGetValue(d.RollBarcode ?? "", out var inv);
                    return new
                    {
                        itemCode = d.ItemCode ?? "",
                        itemName = d.ItemName ?? "",
                        quality = d.Quality ?? "",
                        colour = d.Colour ?? "",
                        poNumber = inv?.PONumber ?? "",
                        lotNo = inv?.LotNo ?? "",
                        sequenceNumber = d.RollBarcode ?? "",
                        qty = d.Quantity
                    };
                }).ToList();

                return Json(new
                {
                    success = true,
                    transactionOrderId = issuing.TransactionOrderId,
                    transactionDate = issuing.TransactionDate,
                    fromFactoryName = fromFactoryName ?? issuing.FromFactoryCode,
                    toName = interFactory
                        ? (toFactoryName ?? issuing.ToFactoryCode)
                        : (toWarehouseName ?? issuing.ToWarehouseCode),
                    processedRolls = rolls
                });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = $"Error: {ex.Message}" });
            }
        }

        // GET: Issuing/GetManualTransferNoteData - rebuilds the Manual Transfer Note of a past transfer
        [HttpGet]
        public async Task<IActionResult> GetManualTransferNoteData(int id)
        {
            try
            {
                var m = await _context.ManualTransfers.Include(x => x.Details).FirstOrDefaultAsync(x => x.ManualTransferId == id);
                if (m == null)
                    return Json(new { success = false, message = "Manual transfer not found" });

                var factoryNames = await _context.Factory
                    .Where(f => f.FactoryCode == m.FromFactoryCode || f.FactoryCode == m.ToFactoryCode)
                    .ToDictionaryAsync(f => f.FactoryCode, f => f.FactoryName);
                string Name(string code) => factoryNames.TryGetValue(code, out var n) ? n : code;

                return Json(new
                {
                    success = true,
                    manualTransferNo = m.ManualTransferNo,
                    fromFactoryName = Name(m.FromFactoryCode),
                    toFactoryName = Name(m.ToFactoryCode),
                    address = m.Address,
                    transferDate = m.TransferDate,
                    vehicleNo = m.VehicleNo,
                    totalQty = m.TotalQty,
                    totalRolls = m.TotalRolls,
                    recipientName = m.RecipientName,
                    preparedBy = m.PreparedBy,
                    authorizedBy = m.AuthorizedBy,
                    details = m.Details.Select(d => new { po = d.PO, itemCode = d.ItemCode, description = d.Description, uom = d.UOM, qty = d.Qty, numberOfRolls = d.NumberOfRolls })
                });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = $"Error: {ex.Message}" });
            }
        }

        // GET: Issuing/GetItemCodes
        [HttpGet]
        public async Task<IActionResult> GetItemCodes(string searchTerm)
        {
            try
            {
                var query = _context.ItemMaster.AsQueryable();

                if (!string.IsNullOrEmpty(searchTerm))
                {
                    query = query.Where(i =>
                        i.ItemCode.Contains(searchTerm) ||
                        i.ItemName.Contains(searchTerm));
                }

                var items = await query
                    .OrderByDescending(i => i.CreatedOn)
                    .Take(10)
                    .Select(i => new
                    {
                        i.ItemCode,
                        i.ItemName,
                        i.Quality,
                        i.Color,
                        i.UOM
                    })
                    .ToListAsync();

                return Json(new { success = true, items });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = $"Error: {ex.Message}" });
            }
        }

        // GET: Issuing/ValidateBulkRoll
        [HttpGet]
        public async Task<IActionResult> ValidateBulkRoll(string rollBarcode, string itemCode)
        {
            try
            {
                if (string.IsNullOrEmpty(rollBarcode))
                    return Json(new { success = false, message = "Roll barcode is required" });

                // Item code is optional: when it is blank the roll barcode decides the item,
                // so the screen can auto-fill the Item Code from the first scanned roll.
                ItemMaster item;
                InvoiceItem invoiceItem;
                if (string.IsNullOrEmpty(itemCode))
                {
                    invoiceItem = await _context.InvoiceItemDetails
                        .Include(ii => ii.Invoice)
                        .ThenInclude(i => i.Supplier)
                        .Include(ii => ii.Item)
                        .FirstOrDefaultAsync(ii => ii.SequenceNumber == rollBarcode);
                    if (invoiceItem == null)
                        return Json(new { success = false, message = $"Roll '{rollBarcode}' not found. Verify the barcode." });
                    item = await _context.ItemMaster.FirstOrDefaultAsync(i => i.ItemID == invoiceItem.ItemID);
                    if (item == null)
                        return Json(new { success = false, message = $"Item for roll '{rollBarcode}' not found" });
                }
                else
                {
                    item = await _context.ItemMaster.FirstOrDefaultAsync(i => i.ItemCode == itemCode);
                    if (item == null)
                        return Json(new { success = false, message = $"Item code '{itemCode}' not found" });

                    invoiceItem = await _context.InvoiceItemDetails
                        .Include(ii => ii.Invoice)
                        .ThenInclude(i => i.Supplier)
                        .Include(ii => ii.Item)
                        .FirstOrDefaultAsync(ii =>
                            ii.SequenceNumber == rollBarcode &&
                            ii.ItemID == item.ItemID);

                    if (invoiceItem == null)
                    {
                        return Json(new
                        {
                            success = false,
                            message = $"Roll '{rollBarcode}' not found for item '{itemCode}'. Verify the barcode and item code."
                        });
                    }
                }

                if (!string.IsNullOrEmpty(invoiceItem.IssueQty) &&
                    invoiceItem.IssueQty != "0" &&
                    decimal.TryParse(invoiceItem.IssueQty, out decimal issueQty) &&
                    issueQty >= (invoiceItem.QtyMTS ?? 0))
                {
                    return Json(new
                    {
                        success = false,
                        message = $"Roll '{rollBarcode}' has already been fully issued (Issued: {invoiceItem.IssueQty})"
                    });
                }

                return Json(new
                {
                    success = true,
                    data = new
                    {
                        itemCode = item.ItemCode,
                        itemName = item.ItemName ?? "",
                        sequenceNumber = invoiceItem.SequenceNumber ?? "",
                        supplier = invoiceItem.Invoice?.Supplier?.SName ?? "",
                        po = invoiceItem.PONumber ?? "",
                        invoice = invoiceItem.Invoice?.InvoiceNumber ?? "",
                        invoiceId = invoiceItem.InvoiceID,
                        rollNo = invoiceItem.RollNumber ?? "",
                        lot = invoiceItem.LotNo ?? "",
                        qty = invoiceItem.QtyMTS ?? 0,
                        uom = item.UOM ?? "MTS",
                        quality = invoiceItem.Quality ?? item.Quality ?? "",
                        colour = invoiceItem.Colour ?? item.Color ?? "",
                        cutWidth = invoiceItem.CutWidth,
                        gsm = invoiceItem.GSM,
                        netWeightKG = invoiceItem.NetWeightKG,
                        currentStatus = invoiceItem.Status ?? ""
                    }
                });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = $"Error: {ex.Message}" });
            }
        }

        // POST: Issuing/MoveInTransit
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> MoveInTransit([FromBody] MoveInTransitModel model)
        {
            try
            {
                if (model == null || model.Rolls == null || model.Rolls.Count == 0)
                    return Json(new { success = false, message = "No rolls provided for move in transit" });

                // Warehouse / location are no longer picked for a transfer - the rolls
                // keep the location they already have.
                var updatedRolls = new List<object>();
                var skippedRolls = new List<object>();

                foreach (var roll in model.Rolls)
                {
                    if (string.IsNullOrEmpty(roll.SequenceNumber))
                    {
                        skippedRolls.Add(new { sequenceNumber = roll.SequenceNumber ?? "", reason = "Empty sequence number" });
                        continue;
                    }

                    var invoiceItem = await _context.InvoiceItemDetails
                        .FirstOrDefaultAsync(ii => ii.SequenceNumber == roll.SequenceNumber);

                    if (invoiceItem != null)
                    {
                        var previousStatus = invoiceItem.Status;
                        invoiceItem.Status = "InTransit";
                        if (!string.IsNullOrEmpty(model.LocationSequenceNumber))
                            invoiceItem.LocationRefNo = model.LocationSequenceNumber;
                        _context.InvoiceItemDetails.Update(invoiceItem);

                        updatedRolls.Add(new
                        {
                            sequenceNumber = roll.SequenceNumber,
                            previousStatus = previousStatus ?? "",
                            newStatus = "InTransit",
                            locationRefNo = model.LocationSequenceNumber
                        });
                    }
                    else
                    {
                        skippedRolls.Add(new
                        {
                            sequenceNumber = roll.SequenceNumber,
                            reason = "Roll not found in InvoiceItemDetails"
                        });
                    }
                }

                if (updatedRolls.Count == 0)
                    return Json(new { success = false, message = "No valid rolls found to update" });

                await _context.SaveChangesAsync();

                return Json(new
                {
                    success = true,
                    message = $"{updatedRolls.Count} roll(s) moved to In Transit status",
                    updatedCount = updatedRolls.Count,
                    updatedRolls = updatedRolls,
                    skippedRolls = skippedRolls
                });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = $"Error: {ex.Message}" });
            }
        }

        // POST: Issuing/ProcessBulkTransfer
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ProcessBulkTransfer([FromBody] BulkTransferModel model)
        {
            try
            {
                if (model == null || model.Rolls == null || model.Rolls.Count == 0)
                    return Json(new { success = false, message = "No rolls provided for bulk transfer" });

                if (string.IsNullOrEmpty(model.FromFactoryCode))
                    return Json(new { success = false, message = "From Factory is required" });

                if (string.IsNullOrEmpty(model.ToFactoryCode))
                    return Json(new { success = false, message = "To Factory is required" });

                if (model.FromFactoryCode == model.ToFactoryCode)
                    return Json(new { success = false, message = "From Factory and To Factory must be different" });

                var fromFactory = await _context.Factory.FirstOrDefaultAsync(f => f.FactoryCode == model.FromFactoryCode);
                if (fromFactory == null)
                    return Json(new { success = false, message = $"From factory '{model.FromFactoryCode}' not found" });

                var toFactory = await _context.Factory.FirstOrDefaultAsync(f => f.FactoryCode == model.ToFactoryCode);
                if (toFactory == null)
                    return Json(new { success = false, message = $"To factory '{model.ToFactoryCode}' not found" });

                var transactionOrderId = await GenerateNextTransactionId();

                var issuingRecord = new Issuing
                {
                    TransactionOrderId = transactionOrderId,
                    FromFactoryCode = model.FromFactoryCode,
                    ToFactoryCode = model.ToFactoryCode,
                    ToWarehouseCode = "0",
                    TransactionDate = model.TransactionDate,
                    Remarks = $"Bulk transfer - {model.Rolls.Count} rolls from {fromFactory.FactoryName} to {toFactory.FactoryName}",
                    CreatedBy = User.Identity?.Name ?? "System",
                    CreatedDate = DateTime.Now
                };

                _context.Add(issuingRecord);
                await _context.SaveChangesAsync();

                var issuingDetails = new List<IssuingDetail>();
                var processedRolls = new List<object>();
                var skippedRolls = new List<object>();
                var itemSummaryDict = new Dictionary<string, BulkItemSummary>();

                foreach (var roll in model.Rolls)
                {
                    var invoiceItem = await _context.InvoiceItemDetails
                        .Include(ii => ii.Item)
                        .FirstOrDefaultAsync(ii => ii.SequenceNumber == roll.SequenceNumber);

                    // A parent closed by Split has no qty left - its stock is on the new split rolls.
                    if (invoiceItem != null && (invoiceItem.NoCount ?? 0) > 0 && FabricBalance(invoiceItem) <= 0)
                    {
                        skippedRolls.Add(new { barcode = roll.SequenceNumber, status = "Skipped", reason = "Roll was split - its qty is on the new split barcodes. Scan those instead." });
                        continue;
                    }

                    if (invoiceItem != null && FabricBalance(invoiceItem) <= 0)
                    {
                        skippedRolls.Add(new { barcode = roll.SequenceNumber, status = "Skipped", reason = "Roll already issued." });
                        continue;
                    }

                    if (invoiceItem != null)
                    {
                        var detail = new IssuingDetail
                        {
                            IssuingId = issuingRecord.Id,
                            LocationBarcode = model.LocationSequenceNumber ?? "",
                            RollBarcode = roll.SequenceNumber,
                            ItemCode = roll.ItemCode,
                            ItemName = invoiceItem.Item?.ItemName ?? "",
                            Quality = invoiceItem.Quality ?? "",
                            Colour = invoiceItem.Colour ?? "",
                            Quantity = invoiceItem.QtyMTS ?? 0,
                            CreatedDate = DateTime.Now,
                            CreatedBy = User.Identity?.Name ?? "System"
                        };
                        issuingDetails.Add(detail);

                        invoiceItem.IssueQty = invoiceItem.QtyMTS?.ToString() ?? "0";
                        invoiceItem.Status = "Issued-InTransit";
                        if (!string.IsNullOrEmpty(model.LocationSequenceNumber))
                            invoiceItem.LocationRefNo = model.LocationSequenceNumber;
                        invoiceItem.UpdatedAt = DateTime.Now;
                        invoiceItem.ModifiedBy = User.Identity?.Name ?? "System";
                        _context.InvoiceItemDetails.Update(invoiceItem);

                        var itemCode = roll.ItemCode ?? invoiceItem.Item?.ItemCode ?? "";
                        var itemName = invoiceItem.Item?.ItemName ?? "";
                        var quality = invoiceItem.Quality ?? "";
                        var colour = invoiceItem.Colour ?? "";
                        var lotNo = invoiceItem.LotNo ?? "";
                        var qty = invoiceItem.QtyMTS ?? 0;

                        if (!itemSummaryDict.ContainsKey(itemCode))
                        {
                            itemSummaryDict[itemCode] = new BulkItemSummary
                            {
                                ItemCode = itemCode,
                                ItemName = itemName,
                                Quality = quality,
                                Colour = colour,
                                TotalQty = 0,
                                RollCount = 0,
                                Rolls = new List<BulkRollDetail>()
                            };
                        }
                        itemSummaryDict[itemCode].TotalQty += qty;
                        itemSummaryDict[itemCode].RollCount++;
                        itemSummaryDict[itemCode].Rolls.Add(new BulkRollDetail
                        {
                            SequenceNumber = roll.SequenceNumber,
                            LotNo = lotNo,
                            Qty = qty
                        });

                        processedRolls.Add(new
                        {
                            sequenceNumber = roll.SequenceNumber,
                            itemCode = itemCode,
                            itemName = itemName,
                            quality = quality,
                            colour = colour,
                            lotNo = lotNo,
                            qty = qty
                        });
                    }
                    else
                    {
                        skippedRolls.Add(new
                        {
                            sequenceNumber = roll.SequenceNumber,
                            reason = "Roll not found in InvoiceItemDetails"
                        });
                    }
                }

                if (issuingDetails.Count == 0)
                {
                    _context.Remove(issuingRecord);
                    await _context.SaveChangesAsync();
                    return Json(new
                    {
                        success = false,
                        message = "No rolls were issued - the scanned rolls are already issued or were not found.",
                        skippedRolls = skippedRolls
                    });
                }

                _context.IssuingDetails.AddRange(issuingDetails);

                using (var dbTransaction = await _context.Database.BeginTransactionAsync())
                {
                    try
                    {
                        await _context.SaveChangesAsync();
                        await dbTransaction.CommitAsync();
                    }
                    catch (Exception ex)
                    {
                        await dbTransaction.RollbackAsync();
                        return Json(new { success = false, message = $"Database error: {ex.Message}" });
                    }
                }

                var itemSummaryList = itemSummaryDict.Values.Select(s => new
                {
                    s.ItemCode,
                    s.ItemName,
                    s.Quality,
                    s.Colour,
                    s.TotalQty,
                    s.RollCount,
                    Rolls = s.Rolls.Select(r => new
                    {
                        r.SequenceNumber,
                        r.LotNo,
                        r.Qty
                    })
                }).ToList();

                var totalQty = itemSummaryList.Sum(i => i.TotalQty);
                var totalRolls = itemSummaryList.Sum(i => i.RollCount);

                return Json(new
                {
                    success = true,
                    message = $"Bulk transfer processed successfully! Transaction ID: {transactionOrderId}",
                    transactionOrderId = transactionOrderId,
                    processedCount = issuingDetails.Count,
                    processedRolls = processedRolls,
                    skippedRolls = skippedRolls,
                    transactionDate = model.TransactionDate.ToString("yyyy-MM-dd"),
                    fromFactoryCode = fromFactory.FactoryCode,
                    fromFactoryName = fromFactory.FactoryName,
                    toFactoryCode = toFactory.FactoryCode,
                    toFactoryName = toFactory.FactoryName,
                    itemSummary = itemSummaryList,
                    totalQty = totalQty,
                    totalRolls = totalRolls
                });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = $"Error: {ex.Message}" });
            }
        }

        private async Task<string> GenerateNextTransactionId()
        {
            // Highest existing number + 1 (not "the last row created"), so two issues saved
            // close together - or an old row with a lower number - can never repeat an ID.
            var ids = await _context.Issuing
                .Where(i => i.TransactionOrderId.StartsWith("TRN"))
                .Select(i => i.TransactionOrderId)
                .ToListAsync();

            int max = 0;
            foreach (var id in ids)
                if (int.TryParse(id.Substring(3), out int n) && n > max) max = n;

            return "TRN" + (max + 1).ToString("D5");
        }

        // GET: InterfactoryIssuing
        [Route("InterfactoryIssuing")]
        [Route("InterfactoryIssuing/Index")]
        public async Task<IActionResult> InterfactoryIndex()
        {
            try
            {
                var factories = await _context.Factory.ToListAsync();
                ViewBag.Factories = factories;
                ViewBag.TodayDate = DateTime.Now.ToString("yyyy-MM-ddTHH:mm");
                ViewBag.UserFactoryCode = User.FindFirst("FactoryCode")?.Value ?? "";

                string nextTransactionId = await GenerateNextTransactionId();

                ViewBag.NextTransactionId = nextTransactionId;
                return View("InterfactoryIndex", new List<Issuing>());
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error in Issuing.InterfactoryIndex: {ex.Message}");
                return View("Error", new ErrorViewModel { RequestId = Activity.Current?.Id ?? HttpContext.TraceIdentifier });
            }
        }

        [HttpGet]
        public async Task<JsonResult> GetItemMasterSuggestions(string searchTerm)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(searchTerm))
                    return Json(new { success = true, items = new List<object>() });

                var items = await _context.ItemMaster
                    .Where(i => i.ActiveStatus == true &&
                           (i.ItemCode.Contains(searchTerm) || i.ItemName.Contains(searchTerm)))
                    .Select(i => new
                    {
                        i.ItemCode,
                        ItemName = i.ItemName ?? "",
                        UOM = i.UOM ?? "",
                        Quality = i.Quality ?? "",
                        Color = i.Color ?? ""
                    })
                    .Take(20)
                    .ToListAsync();

                return Json(new { success = true, items });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = "Error searching items: " + ex.Message });
            }
        }

        [HttpPost]
        public async Task<JsonResult> SaveManualTransfer([FromBody] ManualTransferSaveDto model)
        {
            using var transaction = await _context.Database.BeginTransactionAsync();
            try
            {
                if (string.IsNullOrWhiteSpace(model.FromFactoryCode))
                    return Json(new { success = false, message = "From Factory is required." });
                if (string.IsNullOrWhiteSpace(model.ToFactoryCode))
                    return Json(new { success = false, message = "To Factory is required." });
                if (model.FromFactoryCode == model.ToFactoryCode)
                    return Json(new { success = false, message = "From Factory and To Factory must be different." });
                if (model.Details == null || model.Details.Count == 0)
                    return Json(new { success = false, message = "At least one item row is required." });

                string transferNo;
                try
                {
                    var lastTransfer = await _context.ManualTransfers
                        .OrderByDescending(m => m.ManualTransferId)
                        .FirstOrDefaultAsync();
                    int nextNumber = (lastTransfer != null ? lastTransfer.ManualTransferId : 0) + 1;
                    transferNo = $"MT-{nextNumber:D6}";
                }
                catch
                {
                    transferNo = "MT-000001";
                }

                if (!string.IsNullOrWhiteSpace(model.ManualTransferNo))
                    transferNo = model.ManualTransferNo;

                decimal totalQty = model.Details.Sum(d => d.Qty);
                int totalRolls = model.Details.Sum(d => d.NumberOfRolls);

                var header = new ManualTransfer
                {
                    ManualTransferNo = transferNo,
                    FromFactoryCode = model.FromFactoryCode ?? "",
                    ToFactoryCode = model.ToFactoryCode ?? "",
                    Address = model.Address ?? "",
                    TransferDate = model.TransferDate,
                    VehicleNo = model.VehicleNo ?? "",
                    TotalQty = totalQty,
                    TotalRolls = totalRolls,
                    RecipientName = model.RecipientName ?? "",
                    PreparedBy = model.PreparedBy ?? "",
                    AuthorizedBy = model.AuthorizedBy ?? "",
                    CreatedDate = DateTime.Now,
                    CreatedBy = User.Identity?.Name ?? "System",
                    ActiveStatus = true
                };

                _context.ManualTransfers.Add(header);
                await _context.SaveChangesAsync();

                foreach (var detail in model.Details)
                {
                    var det = new ManualTransferDetail
                    {
                        ManualTransferId = header.ManualTransferId,
                        PO = detail.PO ?? "",
                        ItemCode = detail.ItemCode ?? "",
                        Description = detail.Description ?? "",
                        UOM = detail.UOM ?? "",
                        Qty = detail.Qty,
                        NumberOfRolls = detail.NumberOfRolls,
                        CreatedDate = DateTime.Now
                    };
                    _context.ManualTransferDetails.Add(det);
                }

                await _context.SaveChangesAsync();
                await transaction.CommitAsync();

                var fromFactory = await _context.Factory.FirstOrDefaultAsync(f => f.FactoryCode == model.FromFactoryCode);
                var toFactory = await _context.Factory.FirstOrDefaultAsync(f => f.FactoryCode == model.ToFactoryCode);

                return Json(new
                {
                    success = true,
                    message = "Manual Transfer saved successfully!",
                    manualTransferId = header.ManualTransferId,
                    manualTransferNo = transferNo,
                    totalQty = totalQty,
                    totalRolls = totalRolls,
                    fromFactoryCode = model.FromFactoryCode,
                    toFactoryCode = model.ToFactoryCode,
                    fromFactoryName = fromFactory?.FactoryName ?? model.FromFactoryCode,
                    toFactoryName = toFactory?.FactoryName ?? model.ToFactoryCode,
                    transferDate = header.TransferDate.ToString("yyyy-MM-ddTHH:mm:ss"),
                    address = header.Address,
                    vehicleNo = header.VehicleNo,
                    recipientName = header.RecipientName,
                    preparedBy = header.PreparedBy,
                    authorizedBy = header.AuthorizedBy,
                    details = model.Details.Select(d => new
                    {
                        d.PO,
                        d.ItemCode,
                        d.Description,
                        d.UOM,
                        d.Qty,
                        d.NumberOfRolls
                    }).ToList()
                });
            }
            catch (Exception ex)
            {
                await transaction.RollbackAsync();
                var innerMsg = ex.InnerException?.Message ?? "";
                var fullError = string.IsNullOrEmpty(innerMsg) ? ex.Message : $"{ex.Message} | Inner: {innerMsg}";
                return Json(new { success = false, message = "Error saving manual transfer: " + fullError });
            }
        }

        [HttpGet]
        public async Task<JsonResult> GetNextManualTransferNo()
        {
            try
            {
                var lastTransfer = await _context.ManualTransfers
                    .OrderByDescending(m => m.ManualTransferId)
                    .FirstOrDefaultAsync();
                int nextNumber = (lastTransfer?.ManualTransferId ?? 0) + 1;
                string transferNo = $"MT-{nextNumber:D6}";
                return Json(new { success = true, nextNo = transferNo });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = ex.Message });
            }
        }
    }

    // ===== MODEL CLASSES =====
    public class ScannedItemsModel
    {
        public string FromFactoryCode { get; set; }
        public List<LocationData> Locations { get; set; } = new List<LocationData>();
    }

    public class LocationData
    {
        public string Location { get; set; }
        public string WarehouseCode { get; set; }
        public string ToFactoryCode { get; set; }
        public List<RollData> Rolls { get; set; } = new List<RollData>();
    }

    public class RollData
    {
        public string Barcode { get; set; }
        public string ItemCode { get; set; }
        public decimal Qty { get; set; }
        public string LotNo { get; set; }
    }

    public class ProcessScannedItemsModel
    {
        public string FromFactoryCode { get; set; }
        public string WareHouseCode { get; set; }                  // NEW
        public string LocationSequenceNumber { get; set; }         // NEW
        public int MrnId { get; set; }
        public List<LocationData> Locations { get; set; } = new List<LocationData>();
        public List<MRNItemDetails> MRNItems { get; set; } = new List<MRNItemDetails>();
    }

    public class MRNItemDetails
    {
        public string ItemCode { get; set; }
        public string ItemName { get; set; }
        public string Quality { get; set; }
        public string Color { get; set; }
        public string MakerRefNo { get; set; }
        public string BuyerPO { get; set; }
        public decimal RequestLength { get; set; }
    }

    public class SplitFabricModel
    {
        public List<SplitFabricEntry> Entries { get; set; } = new List<SplitFabricEntry>();
    }

    public class SplitFabricEntry
    {
        public string Barcode { get; set; }
        public decimal QtyMTS { get; set; }
        public decimal SplitQty { get; set; }
        public int NoCount { get; set; }
    }

    public class SplitFabric
    {
        public int Id { get; set; }
        public string Barcode { get; set; }
        public decimal OriginalQtyMTS { get; set; }
        public decimal SplitQty { get; set; }
        public string CreatedBy { get; set; }
        public DateTime CreatedDate { get; set; }
    }

    public class SplitAccessoriesModel
    {
        public List<SplitAccessoryEntry> Entries { get; set; } = new List<SplitAccessoryEntry>();
    }

    public class SplitAccessoryEntry
    {
        public string RNumber { get; set; }
        public decimal SplitQty { get; set; }
    }

    public class RollInfo
    {
        public string Barcode { get; set; }
        public decimal Quantity { get; set; }
        public string LotNo { get; set; }
    }

    public class BulkTransferModel
    {
        public string FromFactoryCode { get; set; }
        public string ToFactoryCode { get; set; }
        public DateTime TransactionDate { get; set; }
        public string WareHouseCode { get; set; }
        public string LocationSequenceNumber { get; set; }
        public List<BulkTransferRoll> Rolls { get; set; } = new List<BulkTransferRoll>();
    }

    public class BulkTransferRoll
    {
        public string ItemCode { get; set; }
        public string SequenceNumber { get; set; }
    }

    public class InterFactoryHistoryRow
    {
        public string Section { get; set; }
        public int Id { get; set; }
        public string No { get; set; }
        public DateTime Date { get; set; }
        public string FromFactory { get; set; }
        public string ToFactory { get; set; }
        public int Rolls { get; set; }
        public decimal Qty { get; set; }
        public string CreatedBy { get; set; }
    }

    public class MoveInTransitModel
    {
        public string FromFactoryCode { get; set; }
        public string WareHouseCode { get; set; }
        public string LocationSequenceNumber { get; set; }
        public List<MoveInTransitRoll> Rolls { get; set; } = new List<MoveInTransitRoll>();
    }

    public class MoveInTransitRoll
    {
        public string SequenceNumber { get; set; }
        public string ItemCode { get; set; }
    }

    public class BulkItemSummary
    {
        public string ItemCode { get; set; }
        public string ItemName { get; set; }
        public string Quality { get; set; }
        public string Colour { get; set; }
        public decimal TotalQty { get; set; }
        public int RollCount { get; set; }
        public List<BulkRollDetail> Rolls { get; set; }
    }

    public class BulkRollDetail
    {
        public string SequenceNumber { get; set; }
        public string LotNo { get; set; }
        public decimal Qty { get; set; }
    }
}