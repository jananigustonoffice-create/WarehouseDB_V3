using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using StoresManagementSystem.Data;
using StoresManagementSystem.Models;
using System.Linq;
using System.Threading.Tasks;

namespace StoresManagementSystem.Controllers
{
    public class InTransitReportController : Controller
    {
        private readonly StoresDbContext _context;

        public InTransitReportController(StoresDbContext context)
        {
            _context = context;
        }

        // GET: /InTransitReport
        public async Task<IActionResult> Index()
        {
            var factories = await _context.Factory
                .OrderBy(f => f.FactoryName)
                .ToListAsync();

            var model = new InTransitReportViewModel
            {
                Factories = factories
            };

            return View(model);
        }

        // GET: /InTransitReport/GetIssuingByFactory?factoryCode=FAC001
        // IN-Transit: ToFactoryCode = selected factory
        [HttpGet]
        public async Task<JsonResult> GetIssuingByFactory(string factoryCode)
        {
            if (string.IsNullOrEmpty(factoryCode))
                return Json(new List<object>());

            var issuingList = await _context.Issuing
                .Where(i => i.ToFactoryCode == factoryCode
                         && i.Remarks.Contains("Bulk transfer"))
                .OrderByDescending(i => i.TransactionDate)
                .Select(i => new
                {
                    i.Id,
                    i.TransactionOrderId,
                    i.FromFactoryCode,
                    FromFactoryName = i.FromFactory != null
                                      ? i.FromFactory.FactoryName
                                      : i.FromFactoryCode,
                    i.ToFactoryCode,
                    ToFactoryName = i.ToFactory != null
                                    ? i.ToFactory.FactoryName
                                    : i.ToFactoryCode,
                    i.ToWarehouseCode,
                    i.TransactionDate,
                    i.Remarks,
                    i.CreatedBy,
                    i.CreatedDate,
                    RollCount = i.IssuingDetails.Count,
                    TotalQuantity = i.IssuingDetails.Sum(d => (decimal?)d.Quantity) ?? 0
                })
                .ToListAsync();

            return Json(issuingList);
        }

        // GET: /InTransitReport/GetOutTransitByFactory?factoryCode=FAC001
        // OUT-Transit: FromFactoryCode = selected factory
        [HttpGet]
        public async Task<JsonResult> GetOutTransitByFactory(string factoryCode)
        {
            if (string.IsNullOrEmpty(factoryCode))
                return Json(new List<object>());

            var issuingList = await _context.Issuing
                .Where(i => i.FromFactoryCode == factoryCode
                         && i.Remarks.Contains("Bulk transfer"))
                .OrderByDescending(i => i.TransactionDate)
                .Select(i => new
                {
                    i.Id,
                    i.TransactionOrderId,
                    i.FromFactoryCode,
                    FromFactoryName = i.FromFactory != null
                                      ? i.FromFactory.FactoryName
                                      : i.FromFactoryCode,
                    i.ToFactoryCode,
                    ToFactoryName = i.ToFactory != null
                                    ? i.ToFactory.FactoryName
                                    : i.ToFactoryCode,
                    i.ToWarehouseCode,
                    i.TransactionDate,
                    i.Remarks,
                    i.CreatedBy,
                    i.CreatedDate,
                    RollCount = i.IssuingDetails.Count,
                    TotalQuantity = i.IssuingDetails.Sum(d => (decimal?)d.Quantity) ?? 0
                })
                .ToListAsync();

            return Json(issuingList);
        }

        // GET: /InTransitReport/GetIssuingDetails?issuingId=5
        [HttpGet]
        public async Task<JsonResult> GetIssuingDetails(int issuingId)
        {
            var details = await _context.IssuingDetails
                .Where(d => d.IssuingId == issuingId)
                .OrderBy(d => d.RollBarcode)
                .Select(d => new
                {
                    d.Id,
                    d.IssuingId,
                    d.LocationBarcode,
                    d.RollBarcode,
                    d.ItemCode,
                    d.ItemName,
                    d.Quality,
                    d.Colour,
                    d.Quantity,
                    d.CreatedDate,
                    d.CreatedBy
                })
                .ToListAsync();

            return Json(new
            {
                TransactionOrderId = _context.Issuing
                    .Where(i => i.Id == issuingId)
                    .Select(i => i.TransactionOrderId)
                    .FirstOrDefault(),
                TotalRolls = details.Count,
                TotalQuantity = details.Sum(d => d.Quantity),
                Details = details
            });
        }
    }
}