using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using StoresManagementSystem.Data;
using StoresManagementSystem.Models;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;

namespace StoresManagementSystem.Controllers
{
    // Module Management > Return > Accessories.
    //   Same Factory - returned within the logged-in user's factory, always
    //                  against a barcode (RefNo), in one of two modes:
    //       NewBarcode : scan the barcode, enter qty -> a NEW return barcode
    //                    (ACC<factory>R<7 digits>, its own AccessoriesDetails
    //                    row) is created and printed; it can be stored / issued
    //                    like any other barcode.
    //       Existing   : search the Item Code, pick one of the recently issued
    //                    barcodes, enter qty -> the qty is added back onto that
    //                    barcode (Issuing shows it in Return Qty / Remaining).
    //   Inter Factory - returned from another factory into the user's factory;
    //                   the barcode (Ref No) is scanned, qty added back onto it.
    // Returns without a new barcode are also added to the item's balance in
    // Accessories Inventory Status and Item Master.
    [Authorize]
    public class AccessoriesReturnController : Controller
    {
        private readonly StoresDbContext _context;

        public AccessoriesReturnController(StoresDbContext context)
        {
            _context = context;
        }

        private string CurrentFactoryCode => User.FindFirst("FactoryCode")?.Value;
        private string CurrentUser => User?.Identity?.Name ?? "System";

        private static decimal ParseQty(string s) =>
            decimal.TryParse((s ?? "").Replace(",", ""), NumberStyles.Any, CultureInfo.InvariantCulture, out var v) ? v : 0m;

        public async Task<IActionResult> Index()
        {
            ViewBag.FactoryCode = CurrentFactoryCode;
            ViewBag.OtherFactories = await _context.Factory
                .Where(f => !f.IsDeleted && f.FactoryCode != CurrentFactoryCode)
                .OrderBy(f => f.FactoryCode)
                .AsNoTracking()
                .ToListAsync();
            return View();
        }

        // GET: AccessoriesReturn/SearchItems?term=...
        // Item Code autosuggest - active Accessories items from Item Master.
        [HttpGet]
        public async Task<IActionResult> SearchItems(string term = "")
        {
            var query = _context.ItemMaster
                .Where(i => !i.IsDeleted && i.ActiveStatus && i.ItemType == "Accessories")
                .AsNoTracking();

            if (!string.IsNullOrWhiteSpace(term))
            {
                term = term.Trim();
                query = query.Where(i => i.ItemCode.Contains(term) || i.ItemName.Contains(term));
            }

            var items = await query
                .OrderBy(i => i.ItemCode)
                .Take(50)
                .Select(i => new { itemCode = i.ItemCode, itemName = i.ItemName, uom = i.UOM })
                .ToListAsync();

            return Json(new { success = true, items });
        }

        private class RefNoInfo
        {
            public AccessoriesDetail Detail { get; set; }
            public string RefNo { get; set; }
            public string ItemCode { get; set; }
            public string ItemName { get; set; }
            public string Uom { get; set; }
            public decimal IssuedQty { get; set; }
            public decimal ReturnedQty { get; set; }
        }

        // The returned item's barcode (AccessoriesDetails.SequenceNumber). Item
        // name and UOM come from Item Master when the code is there, else from
        // the barcode row. ReturnedQty = every return already booked against it.
        private async Task<RefNoInfo> FindRefNo(string refNo)
        {
            if (string.IsNullOrWhiteSpace(refNo)) return null;
            refNo = refNo.Trim();

            var detail = await _context.AccessoriesDetails
                .AsNoTracking()
                .Include(d => d.Header)
                .Include(d => d.Color)
                .Include(d => d.Size)
                .Where(d => d.SequenceNumber == refNo)
                .OrderByDescending(d => d.Id)
                .FirstOrDefaultAsync();
            if (detail == null || string.IsNullOrWhiteSpace(detail.ItemCode)) return null;

            var code = detail.ItemCode.Trim();
            var master = await _context.ItemMaster
                .AsNoTracking()
                .Where(i => !i.IsDeleted && i.ItemType == "Accessories" && i.ItemCode == code)
                .Select(i => new { i.ItemName, i.UOM })
                .FirstOrDefaultAsync();

            var returned = await _context.AccessoriesReturns
                .Where(r => r.RefNo == detail.SequenceNumber)
                .SumAsync(r => (decimal?)r.ReturnQty) ?? 0m;

            return new RefNoInfo
            {
                Detail = detail,
                RefNo = detail.SequenceNumber,
                ItemCode = code,
                ItemName = master?.ItemName ?? detail.ItemName,
                Uom = master?.UOM ?? detail.UOM,
                IssuedQty = ParseQty(detail.IssuQty),
                ReturnedQty = returned
            };
        }

        // GET: AccessoriesReturn/LookupRefNo?refNo=...
        [HttpGet]
        public async Task<IActionResult> LookupRefNo(string refNo)
        {
            var f = await FindRefNo(refNo);
            if (f == null)
                return Json(new { success = false, message = $"Barcode / Ref No '{refNo?.Trim()}' not found." });

            return Json(new
            {
                success = true,
                data = new
                {
                    refNo = f.RefNo,
                    itemCode = f.ItemCode,
                    itemName = f.ItemName,
                    uom = f.Uom,
                    colorName = f.Detail.Color?.ColorName,
                    sizeCode = f.Detail.Size?.SizeCode,
                    poNumber = f.Detail.PONumber,
                    issuedQty = f.IssuedQty,
                    returnedQty = f.ReturnedQty
                }
            });
        }

        // GET: AccessoriesReturn/RecentIssuedBarcodes?itemCode=...
        // Same Factory "Existing" mode: barcodes of this item recently issued
        // from the user's factory (Production issues), newest first, with the
        // PO / Style / MRN / Line of the latest issue and what's already returned.
        [HttpGet]
        public async Task<IActionResult> RecentIssuedBarcodes(string itemCode)
        {
            var factoryCode = CurrentFactoryCode;
            if (string.IsNullOrEmpty(factoryCode))
                return Json(new { success = false, message = "Session expired. Please login again." });
            if (string.IsNullOrWhiteSpace(itemCode))
                return Json(new { success = false, message = "Item Code is required." });

            const string sql = @"
                WITH x AS (
                    SELECT d.RNumber,
                           SUM(d.IssuQty)     AS IssuedQty,
                           MAX(h.CreatedDate) AS LastIssued
                    FROM AccessoriesIssuingDetails d
                    INNER JOIN AccessoriesIssuingHeaders h ON h.Id = d.HeaderId
                    WHERE LTRIM(RTRIM(d.ItemCode)) = @Item
                      AND h.FactoryCode = @Factory
                      AND ISNULL(h.IssueType, '') <> 'InterFactory'
                      AND d.RNumber IS NOT NULL AND d.RNumber <> ''
                    GROUP BY d.RNumber
                )
                SELECT TOP 30 x.RNumber, x.IssuedQty, x.LastIssued,
                       lt.PONumber, lt.Style, lt.MRNNumber, lt.LineNumber, lt.ColorName, lt.SizeCode,
                       ISNULL((SELECT SUM(r.ReturnQty) FROM AccessoriesReturns r WHERE r.RefNo = x.RNumber), 0) AS ReturnedQty
                FROM x
                OUTER APPLY (
                    SELECT TOP 1 h.PONumber, h.Style, h.MRNNumber, h.LineNumber, d.ColorName, d.SizeCode
                    FROM AccessoriesIssuingDetails d
                    INNER JOIN AccessoriesIssuingHeaders h ON h.Id = d.HeaderId
                    WHERE d.RNumber = x.RNumber AND h.FactoryCode = @Factory
                    ORDER BY h.CreatedDate DESC, h.Id DESC
                ) lt
                ORDER BY x.LastIssued DESC;";

            var rows = new List<object>();
            using (var con = new SqlConnection(_context.Database.GetConnectionString()))
            {
                await con.OpenAsync();
                using var cmd = new SqlCommand(sql, con);
                cmd.Parameters.AddWithValue("@Item", itemCode.Trim());
                cmd.Parameters.AddWithValue("@Factory", factoryCode);
                using var rd = await cmd.ExecuteReaderAsync();
                while (await rd.ReadAsync())
                {
                    decimal issued = rd["IssuedQty"] == DBNull.Value ? 0m : Convert.ToDecimal(rd["IssuedQty"]);
                    decimal returned = rd["ReturnedQty"] == DBNull.Value ? 0m : Convert.ToDecimal(rd["ReturnedQty"]);
                    rows.Add(new
                    {
                        refNo = rd["RNumber"] as string,
                        issuedQty = issued,
                        returnedQty = returned,
                        lastIssued = rd["LastIssued"] == DBNull.Value ? (DateTime?)null : Convert.ToDateTime(rd["LastIssued"]),
                        poNumber = rd["PONumber"] as string,
                        style = rd["Style"] as string,
                        mrnNumber = rd["MRNNumber"] as string,
                        lineNumber = rd["LineNumber"] == DBNull.Value ? null : Convert.ToString(rd["LineNumber"]),
                        colorName = rd["ColorName"] as string,
                        sizeCode = rd["SizeCode"] as string
                    });
                }
            }
            return Json(new { success = true, data = rows });
        }

        public class ReturnLineDto
        {
            public string RefNo { get; set; }
            public string ItemCode { get; set; }
            public decimal ReturnQty { get; set; }
            public string Remarks { get; set; }
            // Same Factory only: "NewBarcode" | "Existing"
            public string Mode { get; set; }
        }

        public class SaveReturnModel
        {
            public string ReturnType { get; set; }        // "Same" | "Inter"
            public string FromFactoryCode { get; set; }   // Inter only
            public List<ReturnLineDto> Lines { get; set; } = new List<ReturnLineDto>();
        }

        // Next free "ACC<factory>R<7 digits>" return barcode. Same shape as the
        // excess barcode (ACC<factory>E...) - dash-free so Inventory Status
        // counts it as stock, and the normal R-Number counter skips it (it only
        // counts all-digit suffixes). The UNIQUE index on SequenceNumber is the
        // hard backstop; the range lock is held by the surrounding transaction.
        private async Task<string> NextReturnSequenceNumber(string factoryCode, int offset)
        {
            string prefix = $"ACC{factoryCode}R";
            int prefixLen = prefix.Length;
            string likePattern = prefix.Replace("[", "[[]") + "%";
            long max = await _context.Database
                .SqlQuery<long>($"SELECT ISNULL(MAX(TRY_CONVERT(bigint, SUBSTRING(SequenceNumber, {prefixLen} + 1, 50))), CAST(0 AS bigint)) AS [Value] FROM dbo.AccessoriesDetails WITH (UPDLOCK, HOLDLOCK) WHERE SequenceNumber LIKE {likePattern} AND LEN(SequenceNumber) > {prefixLen} AND SUBSTRING(SequenceNumber, {prefixLen} + 1, 50) NOT LIKE '%[^0-9]%'")
                .SingleAsync();
            return prefix + (max + 1 + offset).ToString("D7");
        }

        // POST: AccessoriesReturn/Save
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Save([FromBody] SaveReturnModel model)
        {
            var factoryCode = CurrentFactoryCode;
            if (string.IsNullOrEmpty(factoryCode))
                return Json(new { success = false, message = "Session expired. Please login again." });

            if (model == null || model.Lines == null || model.Lines.Count == 0)
                return Json(new { success = false, message = "Add at least one item to return." });

            var returnType = string.Equals(model.ReturnType, "Inter", StringComparison.OrdinalIgnoreCase) ? "Inter" : "Same";
            string fromFactory = null;
            if (returnType == "Inter")
            {
                fromFactory = model.FromFactoryCode?.Trim();
                if (string.IsNullOrEmpty(fromFactory))
                    return Json(new { success = false, message = "Select the factory the items are returned from." });
                if (string.Equals(fromFactory, factoryCode, StringComparison.OrdinalIgnoreCase))
                    return Json(new { success = false, message = "From Factory must be a different factory. Use the Same Factory tab instead." });
                if (!await _context.Factory.AnyAsync(f => !f.IsDeleted && f.FactoryCode == fromFactory))
                    return Json(new { success = false, message = $"Factory '{fromFactory}' not found." });
            }

            // Item code / name / UOM always come from the scanned barcode, never
            // trusted from the browser.
            var resolved = new List<(ReturnLineDto Line, RefNoInfo Info, bool NewBarcode)>();
            foreach (var line in model.Lines)
            {
                var f = await FindRefNo(line.RefNo);
                if (f == null)
                    return Json(new { success = false, message = $"Barcode / Ref No '{line.RefNo?.Trim()}' not found." });
                if (line.ReturnQty <= 0)
                    return Json(new { success = false, message = $"Return Qty must be greater than 0 (Ref No {f.RefNo})." });

                var newBarcode = returnType == "Same" &&
                                 string.Equals(line.Mode, "NewBarcode", StringComparison.OrdinalIgnoreCase);
                resolved.Add((line, f, newBarcode));
            }

            // Same Factory: can't return more than was issued from the barcode
            // (counting returns already booked and other lines in this save).
            if (returnType == "Same")
            {
                foreach (var g in resolved.GroupBy(r => r.Info.RefNo, StringComparer.OrdinalIgnoreCase))
                {
                    var info = g.First().Info;
                    var thisSave = g.Sum(r => r.Line.ReturnQty);
                    var canReturn = info.IssuedQty - info.ReturnedQty;
                    if (thisSave > canReturn)
                        return Json(new
                        {
                            success = false,
                            message = $"Ref No {info.RefNo}: return qty {thisSave:0.##} is more than can be returned. " +
                                      $"Issued: {info.IssuedQty:0.##}, already returned: {info.ReturnedQty:0.##}, can return up to {Math.Max(canReturn, 0):0.##}."
                        });
                }
            }

            using var tx = await _context.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
            try
            {
                // ART{Factory}{n:D6} - one number per saved return (all its lines share it).
                var prefix = $"ART{factoryCode}";
                var lastNo = await _context.AccessoriesReturns
                    .Where(r => r.ReturnNo.StartsWith(prefix))
                    .OrderByDescending(r => r.ReturnNo)
                    .Select(r => r.ReturnNo)
                    .FirstOrDefaultAsync();
                int next = 1;
                if (lastNo != null && int.TryParse(lastNo.Substring(prefix.Length), out var n))
                    next = n + 1;
                var returnNo = $"{prefix}{next:D6}";

                var now = DateTime.Now;
                var created = new List<AccessoriesReturn>();
                int newBarcodeCount = 0;
                foreach (var r in resolved)
                {
                    string returnBarcode = null;
                    if (r.NewBarcode)
                    {
                        // The returned stock becomes its own barcode - like a freshly
                        // received one: Qty = returned qty, nothing issued, no
                        // location until it's stored (Location Scan).
                        returnBarcode = await NextReturnSequenceNumber(factoryCode, newBarcodeCount++);
                        var src = r.Info.Detail;
                        _context.AccessoriesDetails.Add(new AccessoriesDetail
                        {
                            HeaderId = src.HeaderId,
                            PONumber = src.PONumber,
                            BatchNo = src.BatchNo ?? string.Empty,
                            ContainerNo = src.ContainerNo ?? string.Empty,
                            ColorId = src.ColorId,
                            SizeId = src.SizeId,
                            ContainerId = src.ContainerId,
                            ItemCode = src.ItemCode,
                            ItemName = src.ItemName,
                            UOM = src.UOM,
                            Qty = r.Line.ReturnQty,
                            SequenceNumber = returnBarcode,
                            UpdateQty = null,
                            IssuQty = "0",
                            NoCount = 0,
                            ModifiedBy = CurrentUser,
                            LastUpdated = now
                        });
                    }

                    var ret = new AccessoriesReturn
                    {
                        ReturnNo = returnNo,
                        ReturnType = returnType,
                        FactoryCode = factoryCode,
                        FromFactoryCode = fromFactory,
                        RefNo = r.Info.RefNo,
                        ItemCode = r.Info.ItemCode,
                        ItemName = r.Info.ItemName,
                        UOM = r.Info.Uom,
                        ReturnQty = r.Line.ReturnQty,
                        Remarks = string.IsNullOrWhiteSpace(r.Line.Remarks) ? null : r.Line.Remarks.Trim(),
                        ReturnedBy = CurrentUser,
                        ReturnedOn = now,
                        ReturnBarcode = returnBarcode,
                        Printed = false
                    };
                    _context.AccessoriesReturns.Add(ret);
                    created.Add(ret);
                }

                await _context.SaveChangesAsync();
                await tx.CommitAsync();

                var labelIds = created.Where(c => c.ReturnBarcode != null).Select(c => c.Id).ToList();
                var labels = labelIds.Count > 0 ? await BuildLabels(labelIds) : new List<object>();

                var msg = $"Return {returnNo} saved ({model.Lines.Count} item(s)).";
                if (labelIds.Count > 0)
                    msg += labelIds.Count == 1 ? " 1 return barcode ready to print." : $" {labelIds.Count} return barcodes ready to print.";
                return Json(new { success = true, message = msg, returnNo, labels });
            }
            catch (Exception ex)
            {
                await tx.RollbackAsync();
                return Json(new { success = false, message = "Error saving return: " + (ex.InnerException?.Message ?? ex.Message) });
            }
        }

        // Label data for return barcodes - same fields as the split / excess
        // accessory barcode label (invoice, supplier, buyer, PO, colour, size...).
        private async Task<List<object>> BuildLabels(List<int> returnIds)
        {
            var factoryCode = CurrentFactoryCode;
            var rets = await _context.AccessoriesReturns
                .AsNoTracking()
                .Where(r => returnIds.Contains(r.Id) && r.ReturnBarcode != null && r.FactoryCode == factoryCode)
                .OrderBy(r => r.Id)
                .ToListAsync();
            var codes = rets.Select(r => r.ReturnBarcode).ToList();

            var details = (await _context.AccessoriesDetails
                    .AsNoTracking()
                    .Include(d => d.Header)
                    .Include(d => d.Color)
                    .Include(d => d.Size)
                    .Where(d => codes.Contains(d.SequenceNumber))
                    .ToListAsync())
                .GroupBy(d => d.SequenceNumber)
                .ToDictionary(g => g.Key, g => g.OrderByDescending(d => d.Id).First());

            var supplierCodes = details.Values.Select(d => d.Header?.SupplierCode).Where(c => !string.IsNullOrEmpty(c)).Distinct().ToList();
            var buyerCodes = details.Values.Select(d => d.Header?.BuyerCode).Where(c => !string.IsNullOrEmpty(c)).Distinct().ToList();
            var suppliers = (await _context.Supplier.AsNoTracking().Where(s => supplierCodes.Contains(s.SCode)).Select(s => new { s.SCode, s.SName }).ToListAsync())
                .GroupBy(s => s.SCode).ToDictionary(g => g.Key, g => g.First().SName);
            var buyers = (await _context.Buyer.AsNoTracking().Where(b => buyerCodes.Contains(b.BCode)).Select(b => new { b.BCode, b.BName }).ToListAsync())
                .GroupBy(b => b.BCode).ToDictionary(g => g.Key, g => g.First().BName);

            var list = new List<object>();
            foreach (var r in rets)
            {
                details.TryGetValue(r.ReturnBarcode, out var d);
                var h = d?.Header;
                string supplierName = h?.SupplierCode != null && suppliers.TryGetValue(h.SupplierCode, out var sn) ? sn : h?.SupplierCode;
                string buyerName = h?.BuyerCode != null && buyers.TryGetValue(h.BuyerCode, out var bn) ? bn : h?.BuyerCode;
                list.Add(new
                {
                    id = r.Id,
                    parentRNumber = r.RefNo,
                    sequenceNumber = r.ReturnBarcode,
                    itemCode = r.ItemCode,
                    itemName = r.ItemName,
                    colorName = d?.Color?.ColorName,
                    sizeName = d?.Size?.SizeCode,
                    poNumber = d?.PONumber,
                    batchNo = d?.BatchNo,
                    containerNo = d?.ContainerNo,
                    uom = r.UOM,
                    qty = r.ReturnQty,
                    invoiceNumber = h?.InvoiceNumber,
                    invoiceDate = h?.InvoiceDate.ToString("dd-MM-yyyy"),
                    impNo = h?.ImpNo,
                    factoryCode = r.FactoryCode,
                    supplierName,
                    buyerName
                });
            }
            return list;
        }

        // POST: AccessoriesReturn/GetLabels  body: [ids]  (reprint from history)
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> GetLabels([FromBody] List<int> ids)
        {
            if (ids == null || ids.Count == 0)
                return Json(new { success = false, message = "Select at least one return barcode." });
            var labels = await BuildLabels(ids);
            if (labels.Count == 0)
                return Json(new { success = false, message = "The selected rows have no return barcode to print." });
            return Json(new { success = true, labels });
        }

        // POST: AccessoriesReturn/MarkPrinted  body: [ids]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> MarkPrinted([FromBody] List<int> ids)
        {
            if (ids == null || ids.Count == 0) return Json(new { success = true, count = 0 });
            var factoryCode = CurrentFactoryCode;
            var rows = await _context.AccessoriesReturns
                .Where(r => ids.Contains(r.Id) && r.ReturnBarcode != null && r.FactoryCode == factoryCode)
                .ToListAsync();
            var now = DateTime.Now;
            foreach (var r in rows)
            {
                r.Printed = true;
                r.PrintedOn = now;
                r.PrintedBy = CurrentUser;
            }
            await _context.SaveChangesAsync();
            return Json(new { success = true, count = rows.Count });
        }

        // GET: AccessoriesReturn/GetHistory?type=Same|Inter&from=...&to=...&itemCode=...
        // Returns saved into the logged-in user's factory.
        [HttpGet]
        public async Task<IActionResult> GetHistory(string type = null, DateTime? from = null, DateTime? to = null, string itemCode = null)
        {
            var factoryCode = CurrentFactoryCode;
            if (string.IsNullOrEmpty(factoryCode))
                return Json(new { success = false, message = "Session expired. Please login again." });

            var query = _context.AccessoriesReturns.AsNoTracking().Where(r => r.FactoryCode == factoryCode);

            if (!string.IsNullOrWhiteSpace(type))
                query = query.Where(r => r.ReturnType == type);
            if (from.HasValue)
                query = query.Where(r => r.ReturnedOn >= from.Value.Date);
            if (to.HasValue)
                query = query.Where(r => r.ReturnedOn <= to.Value.Date.AddDays(1).AddTicks(-1));
            if (!string.IsNullOrWhiteSpace(itemCode))
            {
                var ic = itemCode.Trim();
                query = query.Where(r => r.ItemCode.Contains(ic) || r.ItemName.Contains(ic) || r.RefNo.Contains(ic) || r.ReturnBarcode.Contains(ic));
            }

            var rows = await query
                .OrderByDescending(r => r.Id)
                .Take(500)
                .Select(r => new
                {
                    r.Id,
                    r.ReturnNo,
                    r.ReturnType,
                    r.FromFactoryCode,
                    r.RefNo,
                    r.ReturnBarcode,
                    r.ItemCode,
                    r.ItemName,
                    r.UOM,
                    r.ReturnQty,
                    r.Remarks,
                    r.ReturnedBy,
                    r.ReturnedOn,
                    r.Printed,
                    r.PrintedOn,
                    r.PrintedBy
                })
                .ToListAsync();

            return Json(new { success = true, data = rows });
        }
    }
}
