using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using StoresManagementSystem.Data;
using StoresManagementSystem.Models;
using System.Linq;
using System.Threading.Tasks;
using System.Collections.Generic;
using System;

namespace StoresManagementSystem.Controllers
{
    public class MRNController : Controller
    {
        private readonly StoresDbContext _context;

        public MRNController(StoresDbContext context)
        {
            _context = context;
        }

        // GET: MRN
        public async Task<IActionResult> Index()
        {
            try
            {
                // Generate next MRN number first
                string nextMRNNo = await GenerateNextMRNNo();
                System.Diagnostics.Debug.WriteLine($"Next MRN No: {nextMRNNo}");

                // Get factories for dropdown
                var factories = await _context.Factory
                    .OrderBy(f => f.FactoryName)
                    .ToListAsync();

                // Get buyers for dropdown
                var buyers = await _context.Buyer
                    .OrderBy(b => b.BName)
                    .ToListAsync();

                // Get all Buyer POs
                var buyerPOs = await _context.POMasters
                    .Select(p => p.BuyerPO)
                    .Distinct()
                    .ToListAsync();

                ViewBag.Factories = factories;
                ViewBag.Buyers = buyers;
                ViewBag.BuyerPOs = buyerPOs;
                ViewBag.NextMRNNo = nextMRNNo;

                // Factory of the logged-in user (claim set in LoginController)
                ViewBag.LoginFactoryCode = User.FindFirst("FactoryCode")?.Value;

                // FIX: Pass a new MRN instance to match the view's @model directive
                return View(new MRN());
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error in Index: {ex.Message}");
                throw;
            }
        }

        // GET: MRN/GetNextMRNNo
        [HttpGet]
        public async Task<IActionResult> GetNextMRNNo()
        {
            try
            {
                string nextMRNNo = await GenerateNextMRNNo();
                return Json(new { success = true, nextMRNNo = nextMRNNo });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = ex.Message });
            }
        }

        // POST: MRN/Create
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Create([FromBody] MRNSaveRequest request)
        {
            try
            {
                if (string.IsNullOrEmpty(request.MRN.FactoryCode))
                    return Json(new { success = false, message = "Factory is required" });

                if (string.IsNullOrEmpty(request.MRN.BuyerCode))
                    return Json(new { success = false, message = "Buyer is required" });

                if (string.IsNullOrEmpty(request.MRN.ProductionLine))
                    return Json(new { success = false, message = "Production Line is required" });

                if (string.IsNullOrEmpty(request.MRN.MRNNo))
                    request.MRN.MRNNo = await GenerateNextMRNNo();

                using (var transaction = await _context.Database.BeginTransactionAsync())
                {
                    try
                    {
                        var newMRN = new MRN
                        {
                            MRNNo = request.MRN.MRNNo,
                            FactoryCode = request.MRN.FactoryCode,
                            BuyerCode = request.MRN.BuyerCode,
                            ProductionLine = request.MRN.ProductionLine,
                            MRNDate = request.MRN.MRNDate,
                            Remarks = request.MRN.Remarks,
                            CreatedDate = DateTime.Now,
                            CreatedBy = User.Identity?.Name ?? "System"
                        };

                        _context.MRNMasters.Add(newMRN);
                        await _context.SaveChangesAsync();

                        if (request.Details != null && request.Details.Count > 0)
                        {
                            var existingDetails = await _context.MRNDetails
                                .Where(d => d.MRNId == newMRN.MRNId)
                                .ToListAsync();
                            if (existingDetails.Count > 0)
                                _context.MRNDetails.RemoveRange(existingDetails);

                            foreach (var detail in request.Details)
                            {
                                detail.MRNId = newMRN.MRNId;
                                // The screen shows issued-so-far from earlier MRNs; this
                                // MRN itself starts with nothing issued (Fabric Issue
                                // adds to it), so later MRNs don't double count.
                                detail.CurrentReceived = 0;
                                _context.MRNDetails.Add(detail);
                            }
                            await _context.SaveChangesAsync();
                        }

                        await transaction.CommitAsync();

                        return Json(new
                        {
                            success = true,
                            mrnId = newMRN.MRNId,
                            mrnNo = newMRN.MRNNo,
                            detailsCount = request.Details?.Count ?? 0,
                            message = $"MRN {newMRN.MRNNo} created successfully with {(request.Details?.Count ?? 0)} items!"
                        });
                    }
                    catch (Exception ex)
                    {
                        await transaction.RollbackAsync();
                        throw ex;
                    }
                }
            }
            catch (Exception ex)
            {
                var errorMessage = $"Error creating MRN: {ex.Message}";
                if (ex.InnerException != null)
                    errorMessage += $" (Inner: {ex.InnerException.Message})";

                System.Diagnostics.Debug.WriteLine(errorMessage);
                return Json(new { success = false, message = errorMessage });
            }
        }

        // GET: MRN/GetPODetails
        [HttpGet]
        public async Task<IActionResult> GetPODetails(string buyerPO)
        {
            try
            {
                if (string.IsNullOrEmpty(buyerPO))
                    return Json(new { success = false, message = "Buyer PO is required" });

                var poDetails = await _context.POMasters
                    .Where(p => p.BuyerPO == buyerPO)
                    .FirstOrDefaultAsync();

                if (poDetails == null)
                    return Json(new { success = false, message = "PO not found" });

                var colors = await _context.POMasters
                    .Where(p => p.BuyerPO == buyerPO)
                    .Select(p => p.Color)
                    .Distinct()
                    .ToListAsync();

                var consumptionExists = await _context.ConsumptionMasters
                    .Where(c => c.BuyerPO == buyerPO)
                    .CountAsync() > 0;

                return Json(new
                {
                    success = true,
                    style = poDetails.Style,
                    colors = colors,
                    consumptionExists = consumptionExists
                });
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error in GetPODetails: {ex.Message}");
                return Json(new { success = false, message = ex.Message });
            }
        }

        // GET: MRN/GetConsumptionItems
        [HttpGet]
        public async Task<IActionResult> GetConsumptionItems(string buyerPO, string color = null)
        {
            try
            {
                if (string.IsNullOrEmpty(buyerPO))
                    return Json(new { success = false, message = "Buyer PO is required" });

                var consumptionQuery = _context.ConsumptionMasters
                    .Where(c => c.BuyerPO == buyerPO);

                if (!string.IsNullOrEmpty(color))
                    consumptionQuery = consumptionQuery.Where(c => c.Colour == color);

                var consumptionMaster = await consumptionQuery.FirstOrDefaultAsync();

                if (consumptionMaster == null)
                    return Json(new { success = false, message = "No consumption data found for this Buyer PO" });

                var poIds = await _context.POMasters
                    .Where(p => p.BuyerPO == buyerPO)
                    .Select(p => p.Id)
                    .ToListAsync();

                if (poIds.Count == 0)
                    return Json(new { success = false, message = "No PO records found for this Buyer PO" });

                var totalOrderQty = await _context.PODetails
                    .Where(pd => poIds.Contains(pd.POMasterId))
                    .SumAsync(pd => pd.OrderQty);

                var consumptionItemsQuery = _context.ConsumptionDetails
                    .Where(cd => cd.ConId == consumptionMaster.ConId && !string.IsNullOrWhiteSpace(cd.ItemCode))
                    .Join(
                        _context.ItemMaster,
                        cd => cd.ItemCode.Trim(),
                        im => im.ItemCode,
                        (cd, im) => new MRNItemDto
                        {
                            ItemCode = cd.ItemCode.Trim(),
                            ItemName = im.ItemName,
                            Quality = im.Quality,
                            Color = im.Color,
                            MakerConsumption = cd.MakerConsumption,
                            OrderQty = totalOrderQty,
                            TotalRequest = 0,
                            CurrentReceived = 0,
                            BalanceReceived = 0,
                            RequestLength = 0,
                            MakerRefNo = "",
                            Width = "",
                            Length = "",
                            Model = consumptionMaster.Model ?? "N/A",
                            Colour = consumptionMaster.Colour ?? "N/A",
                            Version = consumptionMaster.Version ?? "N/A",
                            ConsumptionDate = consumptionMaster.Date == default(DateTime) ? "N/A" : consumptionMaster.Date.ToString("yyyy-MM-dd")
                        }
                    )
                    .Distinct();

                var consumptionItems = await consumptionItemsQuery.OrderBy(item => item.ItemCode).ToListAsync();

                if (consumptionItems.Count == 0)
                    return Json(new { success = false, message = "No valid consumption items found" });

                await ApplyIssuedToItems(consumptionItems, buyerPO, consumptionMaster.Colour);

                return Json(new
                {
                    success = true,
                    consumptionMasterId = consumptionMaster.ConId,
                    model = consumptionMaster.Model ?? "N/A",
                    colour = consumptionMaster.Colour ?? "N/A",
                    version = consumptionMaster.Version ?? "N/A",
                    consumptionDate = consumptionMaster.Date == default(DateTime) ? "N/A" : consumptionMaster.Date.ToString("yyyy-MM-dd"),
                    consumptionItems = consumptionItems,
                    totalItems = consumptionItems.Count
                });
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error in GetConsumptionItems: {ex.Message}");
                if (ex.InnerException != null)
                    System.Diagnostics.Debug.WriteLine($"Inner Exception: {ex.InnerException.Message}");

                return Json(new { success = false, message = $"Error loading consumption items: {ex.Message}" });
            }
        }

        // GET: MRN/GetConsumptionItemsSafe
        [HttpGet]
        public async Task<IActionResult> GetConsumptionItemsSafe(string buyerPO, string color = null)
        {
            try
            {
                if (string.IsNullOrEmpty(buyerPO))
                    return Json(new { success = false, message = "Buyer PO is required" });

                var poIds = await _context.POMasters
                    .Where(p => p.BuyerPO == buyerPO)
                    .Select(p => p.Id)
                    .ToListAsync();

                var totalOrderQty = await _context.PODetails
                    .Where(pd => poIds.Contains(pd.POMasterId))
                    .SumAsync(pd => pd.OrderQty);

                var sql = @"
                    SELECT DISTINCT 
                        cd.ItemCode, im.ItemName, im.Quality, im.Color,
                        cd.MakerConsumption, {0} as OrderQty, 0 as TotalRequest,
                        0 as CurrentReceived, 0 as BalanceReceived, 0 as RequestLength,
                        '' as MakerRefNo, '' as Width, '' as Length,
                        cm.Model as Model, cm.Colour as Colour, cm.Version as Version,
                        CONVERT(varchar, cm.Date, 23) as ConsumptionDate
                    FROM ConsumptionMasters cm
                    INNER JOIN ConsumptionDetails cd ON cm.ConId = cd.ConId
                    LEFT JOIN ItemMaster im ON cd.ItemCode = im.ItemCode
                    WHERE cm.BuyerPO = {1} 
                      AND cd.ItemCode IS NOT NULL 
                      AND LTRIM(RTRIM(ISNULL(cd.ItemCode, ''))) != ''";

                var parameters = new List<object> { totalOrderQty, buyerPO };

                if (!string.IsNullOrEmpty(color))
                {
                    sql += " AND cm.Colour = {2}";
                    parameters.Add(color);
                }

                sql += " ORDER BY cd.ItemCode";

                var consumptionItems = await _context.Database
                    .SqlQueryRaw<MRNItemDto>(sql, parameters.ToArray())
                    .ToListAsync();

                if (consumptionItems.Count == 0)
                    return Json(new { success = false, message = "No valid Item Codes found in consumption details" });

                var consumptionMaster = await _context.ConsumptionMasters
                    .FirstOrDefaultAsync(c => c.BuyerPO == buyerPO &&
                        (string.IsNullOrEmpty(color) || c.Colour == color));

                await ApplyIssuedToItems(consumptionItems, buyerPO, consumptionMaster?.Colour);

                return Json(new
                {
                    success = true,
                    consumptionMasterId = consumptionMaster?.ConId ?? 0,
                    model = consumptionMaster?.Model ?? "N/A",
                    colour = consumptionMaster?.Colour ?? "N/A",
                    version = consumptionMaster?.Version ?? "N/A",
                    consumptionDate = consumptionMaster == null || consumptionMaster.Date == default(DateTime) ? "N/A" : consumptionMaster.Date.ToString("yyyy-MM-dd"),
                    consumptionItems = consumptionItems,
                    totalItems = consumptionItems.Count
                });
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error in GetConsumptionItemsSafe: {ex.Message}");
                return Json(new { success = false, message = $"Database Error: {ex.Message}" });
            }
        }

        // Fills Current Received / Balance on freshly loaded consumption items from what
        // earlier MRNs for the same PO + colour + item have already had issued
        // (MRNDetails.CurrentReceived is bumped by Fabric Issue). Balance = Total Request
        // (order qty x consumption) less what is already issued.
        private async Task ApplyIssuedToItems(List<MRNItemDto> items, string buyerPO, string colour)
        {
            var issuedRows = await _context.MRNDetails
                .Where(d => d.BuyerPO == buyerPO && (colour == null || d.Colour == colour))
                .GroupBy(d => d.ItemCode)
                .Select(g => new { ItemCode = g.Key, Issued = g.Sum(d => d.CurrentReceived) })
                .ToListAsync();
            var issued = issuedRows.ToDictionary(x => x.ItemCode, x => x.Issued);

            foreach (var item in items)
            {
                decimal.TryParse(item.MakerConsumption, out var consumption);
                var total = item.OrderQty * consumption;
                issued.TryGetValue(item.ItemCode, out var prior);
                item.TotalRequest = total;
                item.CurrentReceived = prior;
                item.BalanceReceived = Math.Max(0, total - prior);
            }
        }

        // GET: MRN/GetHistory - saved MRNs, optionally for one factory / date range
        [HttpGet]
        public async Task<IActionResult> GetHistory(string factoryCode, DateTime? fromDate, DateTime? toDate)
        {
            try
            {
                var query = _context.MRNMasters.AsQueryable();
                if (!string.IsNullOrEmpty(factoryCode))
                    query = query.Where(m => m.FactoryCode == factoryCode);
                if (fromDate.HasValue)
                    query = query.Where(m => m.MRNDate >= fromDate.Value.Date);
                if (toDate.HasValue)
                    query = query.Where(m => m.MRNDate <= toDate.Value.Date.AddDays(1).AddTicks(-1));

                var rows = await query
                    .OrderByDescending(m => m.MRNDate).ThenByDescending(m => m.MRNId)
                    .Take(500)
                    .Select(m => new
                    {
                        m.MRNId,
                        m.MRNNo,
                        m.MRNDate,
                        FactoryName = m.Factory != null ? m.Factory.FactoryName : "",
                        m.ProductionLine,
                        Pos = m.MRNDetails.Where(d => d.BuyerPO != null && d.BuyerPO != "").Select(d => d.BuyerPO).Distinct().ToList(),
                        ItemCount = m.MRNDetails.Count(),
                        RequestedQty = m.MRNDetails.Sum(d => (decimal?)d.RequestLength) ?? 0,
                        IssuedQty = m.MRNDetails.Sum(d => (decimal?)d.CurrentReceived) ?? 0,
                        m.CreatedBy
                    })
                    .ToListAsync();

                return Json(new { success = true, data = rows });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = ex.Message });
            }
        }

        // GET: MRN/GetHistoryDetails
        [HttpGet]
        public async Task<IActionResult> GetHistoryDetails(int mrnId)
        {
            try
            {
                var rows = await _context.MRNDetails
                    .Where(d => d.MRNId == mrnId)
                    .OrderBy(d => d.DetailId)
                    .Select(d => new
                    {
                        d.BuyerPO, d.ItemCode, d.ItemName, d.Quality, d.Color,
                        d.OrderQty, d.TotalRequest, d.RequestLength,
                        Issued = d.CurrentReceived, d.BalanceReceived
                    })
                    .ToListAsync();
                return Json(new { success = true, data = rows });
            }
            catch (Exception ex)
            {
                return Json(new { success = false, message = ex.Message });
            }
        }

        private async Task<string> GenerateNextMRNNo()
        {
            try
            {
                var lastMRNNo = await _context.MRNMasters
                    .OrderByDescending(m => m.MRNNo)
                    .Select(m => m.MRNNo)
                    .FirstOrDefaultAsync();

                if (!string.IsNullOrEmpty(lastMRNNo))
                {
                    var numericPart = lastMRNNo.Replace("MRN", "");
                    if (int.TryParse(numericPart, out int lastNumber))
                    {
                        return $"MRN{lastNumber + 1:D5}";
                    }
                }
                return "MRN00001";
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error generating MRN number: {ex.Message}");
                return "MRN00001";
            }
        }
    }

    public class MRNSaveRequest
    {
        public MRN MRN { get; set; }
        public List<MRNDetails> Details { get; set; }
    }
}