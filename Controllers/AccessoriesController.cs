using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using StoresManagementSystem.Data;
using StoresManagementSystem.Models;
using OfficeOpenXml;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace StoresManagementSystem.Controllers
{
    [Authorize] // user must be logged in -> FactoryCode claim always available
    public class AccessoriesController : Controller
    {
        private readonly StoresDbContext _context;
        private readonly ILogger<AccessoriesController> _logger;

        public AccessoriesController(StoresDbContext context, ILogger<AccessoriesController> logger)
        {
            _context = context;
            _logger = logger;
        }

        // ==========================================================
        // Factory code of the CURRENTLY LOGGED IN user (from claims)
        // Set in LoginController: new Claim("FactoryCode", user.FactoryCode)
        // ==========================================================
        private string CurrentFactoryCode =>
            User.FindFirst("FactoryCode")?.Value;

        // =========================================================
        // Logged-in username used for every Save / Edit
        // =========================================================
        private string CurrentUser =>
            User?.Identity?.IsAuthenticated == true && !string.IsNullOrWhiteSpace(User.Identity.Name)
                ? User.Identity.Name
                : "SYSTEM";

        // ==================================================
        // Factory dropdown -> ONLY the logged-in factory
        // ==================================================
        private async Task<List<SelectListItem>> GetFactoryListAsync(string factoryCode)
        {
            return await _context.Factory
                .Where(f => f.FactoryCode == factoryCode)
                .Select(f => new SelectListItem { Value = f.FactoryCode, Text = $"{f.FactoryCode} - {f.FactoryName}" })
                .ToListAsync();
        }

        // ==================================================
        // GET: Accessories -> ONLY the login factory's data
        // ==================================================
        public async Task<IActionResult> Index()
        {
            var factoryCode = CurrentFactoryCode;

            if (string.IsNullOrEmpty(factoryCode))
                return RedirectToAction("Index", "Login");

            var viewModel = new AccessoriesIndexViewModel();

            try
            {
                var recentHeaders = await _context.AccessoriesHeaders
                    .Include(h => h.Details)
                    .Where(h => h.FactoryCode == factoryCode)   
                    .OrderByDescending(h => h.Id)
                    .Select(h => new AccessoriesListViewModel
                    {
                        Id = h.Id,
                        InvoiceNumber = h.InvoiceNumber,
                        InvoiceDate = h.InvoiceDate,
                        SupplierCode = h.SupplierCode,
                        SupplierName = _context.Supplier.Where(s => s.SCode == h.SupplierCode).Select(s => s.SName).FirstOrDefault() ?? h.SupplierCode,
                        FactoryCode = h.FactoryCode,
                        FactoryName = _context.Factory.Where(f => f.FactoryCode == h.FactoryCode).Select(f => f.FactoryName).FirstOrDefault() ?? h.FactoryCode,
                        BuyerCode = h.BuyerCode,
                        BuyerName = _context.Buyer.Where(b => b.BCode == h.BuyerCode).Select(b => b.BName).FirstOrDefault() ?? h.BuyerCode,
                        ImpNo = h.ImpNo,
                        CusDecNo = h.CusDecNo,
                        TotalItems = h.Details.Count,
                        TotalQuantity = h.Details.Sum(d => d.Qty),
                        CreatedBy = h.CreatedBy,
                        ModifiedBy = h.ModifiedBy
                    })
                    .ToListAsync();

                viewModel.RecentInvoices = recentHeaders;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading invoice data");
                TempData["ErrorMessage"] = "Error loading invoice data: " + ex.Message;
            }

            try
            {
                viewModel.SupplierList = await _context.Supplier
                    .OrderBy(s => s.SName)
                    .Select(s => new SelectListItem { Value = s.SCode, Text = $"{s.SCode} - {s.SName}" })
                    .ToListAsync();

                // Factory list -> only the login factory
                viewModel.FactoryList = await GetFactoryListAsync(factoryCode);

                viewModel.BuyerList = await _context.Buyer
                    .OrderBy(b => b.BName)
                    .Select(b => new SelectListItem { Value = b.BCode, Text = $"{b.BCode} - {b.BName}" })
                    .ToListAsync();

                viewModel.ColorList = await _context.ColorMasters
                    .OrderBy(c => c.ColorName)
                    .Select(c => new SelectListItem { Value = c.ColorId.ToString(), Text = c.ColorName })
                    .ToListAsync();

                viewModel.SizeList = await _context.SizeMasters
                    .OrderBy(s => s.SizeID)
                    .Select(s => new SelectListItem { Value = s.SizeID.ToString(), Text = s.SizeCode })
                    .ToListAsync();

                viewModel.ContainerTypeList = await _context.ContainerMasters
                    .OrderBy(c => c.ContainerType)
                    .Select(c => new SelectListItem { Value = c.ContainerId.ToString(), Text = c.ContainerType })
                    .ToListAsync();

                viewModel.ItemList = await _context.ItemMaster
                    .Where(i => i.ActiveStatus == true)
                    .OrderBy(i => i.ItemName)
                    .Select(i => new SelectListItem { Value = i.ItemCode, Text = $"{i.ItemCode} - {i.ItemName}" })
                    .ToListAsync();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading dropdown data");
                TempData["ErrorMessage"] = TempData["ErrorMessage"] + " Error loading dropdown data: " + ex.Message;

                viewModel.SupplierList ??= new List<SelectListItem>();
                viewModel.FactoryList ??= new List<SelectListItem>();
                viewModel.BuyerList ??= new List<SelectListItem>();
                viewModel.ColorList ??= new List<SelectListItem>();
                viewModel.SizeList ??= new List<SelectListItem>();
                viewModel.ContainerTypeList ??= new List<SelectListItem>();
                viewModel.ItemList ??= new List<SelectListItem>();
            }

            // For the view
            var factoryName = await _context.Factory
                .Where(f => f.FactoryCode == factoryCode)
                .Select(f => f.FactoryName)
                .FirstOrDefaultAsync();

            ViewBag.CurrentFactoryCode = factoryCode;
            ViewBag.CurrentFactoryName = factoryName ?? factoryCode;
            ViewBag.CurrentFactoryText = $"{factoryCode} - {factoryName ?? factoryCode}";

            return View(viewModel);
        }

        // ==================================================
        // GET: LookupBarcodeInvoice - "All Invoices" search-by-barcode box.
        // Given an R-Number/sequence number, finds which invoice (in the
        // current factory's list) it belongs to.
        // ==================================================
        [HttpGet]
        public async Task<IActionResult> LookupBarcodeInvoice(string barcode)
        {
            if (string.IsNullOrWhiteSpace(barcode))
                return Json(new { success = false, message = "Enter a barcode / sequence number." });

            var factoryCode = CurrentFactoryCode;
            var term = barcode.Trim();

            var detail = await _context.AccessoriesDetails
                .Include(d => d.Header)
                .FirstOrDefaultAsync(d => d.SequenceNumber == term && d.Header.FactoryCode == factoryCode);

            if (detail?.Header == null)
            {
                return Json(new { success = false, message = $"No invoice found for barcode '{term}'." });
            }

            return Json(new
            {
                success = true,
                headerId = detail.Header.Id,
                invoiceNumber = detail.Header.InvoiceNumber,
                itemCode = detail.ItemCode,
                itemName = detail.ItemName
            });
        }

        // ==================================================
        // GET: Create (form data for modal)
        // ==================================================
        [HttpGet]
        public async Task<IActionResult> Create()
        {
            var factoryCode = CurrentFactoryCode;
            if (string.IsNullOrEmpty(factoryCode))
                return Json(new { success = false, message = "Session expired. Please login again." });

            try
            {
                var viewModel = new AccessoriesViewModel
                {
                    InvoiceDate = DateTime.Today,
                    FactoryCode = factoryCode,                       
                    SupplierList = await _context.Supplier
                        .OrderBy(s => s.SName)
                        .Select(s => new SelectListItem { Value = s.SCode, Text = $"{s.SCode} - {s.SName}" })
                        .ToListAsync(),
                    FactoryList = await GetFactoryListAsync(factoryCode),
                    BuyerList = await _context.Buyer
                        .OrderBy(b => b.BName)
                        .Select(b => new SelectListItem { Value = b.BCode, Text = $"{b.BCode} - {b.BName}" })
                        .ToListAsync(),
                    ColorList = await _context.ColorMasters
                        .OrderBy(c => c.ColorName)
                        .Select(c => new SelectListItem { Value = c.ColorId.ToString(), Text = c.ColorName })
                        .ToListAsync(),
                    SizeList = await _context.SizeMasters
                        .OrderBy(s => s.SizeID)
                        .Select(s => new SelectListItem { Value = s.SizeID.ToString(), Text = s.SizeCode })
                        .ToListAsync(),
                    ContainerTypeList = await _context.ContainerMasters
                        .OrderBy(c => c.ContainerType)
                        .Select(c => new SelectListItem { Value = c.ContainerId.ToString(), Text = c.ContainerType })
                        .ToListAsync(),
                    ItemList = await _context.ItemMaster
                        .Where(i => i.ActiveStatus == true)
                        .OrderBy(i => i.ItemName)
                        .Select(i => new SelectListItem { Value = i.ItemCode, Text = $"{i.ItemCode} - {i.ItemName}" })
                        .ToListAsync()
                };

                return Json(new { success = true, data = viewModel });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in Create action");
                return Json(new { success = false, message = ex.Message });
            }
        }

        // ==================================================
        // GET: Edit header (factory checked)
        // ==================================================
        [HttpGet]
        public async Task<IActionResult> Edit(int id)
        {
            var factoryCode = CurrentFactoryCode;
            if (string.IsNullOrEmpty(factoryCode))
                return Json(new { success = false, message = "Session expired. Please login again." });

            try
            {
                var header = await _context.AccessoriesHeaders
                    .Include(h => h.Details)
                    .FirstOrDefaultAsync(h => h.Id == id);

                if (header == null)
                    return Json(new { success = false, message = "Record not found" });

                // Cannot open another factory's record
                if (header.FactoryCode != factoryCode)
                    return Json(new { success = false, message = "This record belongs to another factory." });

                var detailViewModels = new List<AccessoriesDetailItem>();
                foreach (var d in header.Details)
                {
                    string colorName = "", sizeName = "", containerName = "";

                    if (d.ColorId.HasValue)
                    {
                        var color = await _context.ColorMasters.FindAsync(d.ColorId.Value);
                        colorName = color?.ColorName ?? "";
                    }

                    if (d.SizeId.HasValue)
                    {
                        var size = await _context.SizeMasters.FindAsync(d.SizeId.Value);
                        sizeName = size?.SizeCode ?? "";
                    }

                    if (d.ContainerId.HasValue)
                    {
                        var container = await _context.ContainerMasters.FindAsync(d.ContainerId.Value);
                        containerName = container?.ContainerType ?? "";
                    }

                    detailViewModels.Add(new AccessoriesDetailItem
                    {
                        Id = d.Id,
                        SequenceNumber = d.SequenceNumber,
                        PONumber = d.PONumber,
                        BatchNo = d.BatchNo,
                        ContainerNo = d.ContainerNo,
                        ColorId = d.ColorId,
                        ColorName = colorName,
                        SizeId = d.SizeId,
                        SizeName = sizeName,
                        ContainerId = d.ContainerId,
                        ContainerName = containerName,
                        ItemCode = d.ItemCode,
                        ItemName = d.ItemName,
                        UOM = d.UOM,
                        Qty = d.Qty
                    });
                }

                var viewModel = new AccessoriesViewModel
                {
                    Id = header.Id,
                    InvoiceNumber = header.InvoiceNumber,
                    InvoiceDate = header.InvoiceDate,
                    SupplierCode = header.SupplierCode,
                    FactoryCode = header.FactoryCode,
                    BuyerCode = header.BuyerCode,
                    ImpNo = header.ImpNo,
                    CusDecNo = header.CusDecNo,
                    Details = detailViewModels,
                    CreatedBy = header.CreatedBy,
                    CreatedOn = header.CreatedOn,
                    ModifiedBy = header.ModifiedBy,
                    LastUpdated = header.LastUpdated,
                    SupplierList = await _context.Supplier
                        .OrderBy(s => s.SName)
                        .Select(s => new SelectListItem { Value = s.SCode, Text = $"{s.SCode} - {s.SName}" })
                        .ToListAsync(),
                    FactoryList = await GetFactoryListAsync(factoryCode),
                    BuyerList = await _context.Buyer
                        .OrderBy(b => b.BName)
                        .Select(b => new SelectListItem { Value = b.BCode, Text = $"{b.BCode} - {b.BName}" })
                        .ToListAsync(),
                    ColorList = await _context.ColorMasters
                        .OrderBy(c => c.ColorName)
                        .Select(c => new SelectListItem { Value = c.ColorId.ToString(), Text = c.ColorName })
                        .ToListAsync(),
                    SizeList = await _context.SizeMasters
                        .OrderBy(s => s.SizeID)
                        .Select(s => new SelectListItem { Value = s.SizeID.ToString(), Text = s.SizeCode })
                        .ToListAsync(),
                    ContainerTypeList = await _context.ContainerMasters
                        .OrderBy(c => c.ContainerType)
                        .Select(c => new SelectListItem { Value = c.ContainerId.ToString(), Text = c.ContainerType })
                        .ToListAsync(),
                    ItemList = await _context.ItemMaster
                        .Where(i => i.ActiveStatus == true)
                        .OrderBy(i => i.ItemName)
                        .Select(i => new SelectListItem { Value = i.ItemCode, Text = $"{i.ItemCode} - {i.ItemName}" })
                        .ToListAsync()
                };

                return Json(new { success = true, data = viewModel });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Error in Edit action for ID: {id}");
                return Json(new { success = false, message = ex.Message });
            }
        }

        // ==================================================
        // POST: Save (Create/Update) - factory forced from claim
        // ==================================================
        [HttpPost]
        [ValidateAntiForgeryToken]
        [RequestFormLimits(ValueCountLimit = 10000, KeyLengthLimit = 10000, ValueLengthLimit = 10 * 1024 * 1024)]
        [RequestSizeLimit(20_000_000)]
        public async Task<IActionResult> Save(AccessoriesViewModel model)
        {
            var loginFactoryCode = CurrentFactoryCode;

            if (string.IsNullOrEmpty(loginFactoryCode))
                return Json(new { success = false, message = "Session expired. Please login again." });

            try
            {
                ModelState.Remove("SupplierList");
                ModelState.Remove("FactoryList");
                ModelState.Remove("BuyerList");
                ModelState.Remove("ColorList");
                ModelState.Remove("SizeList");
                ModelState.Remove("ContainerTypeList");
                ModelState.Remove("ItemList");

                if (model == null)
                    return Json(new { success = false, message = "No form data was received. The request may be too large or malformed." });

                // Ignore whatever the browser posted - always use the login factory
                model.FactoryCode = loginFactoryCode;

                if (string.IsNullOrWhiteSpace(model.InvoiceNumber))
                    return Json(new { success = false, message = "Invoice Number is required." });

                if (string.IsNullOrWhiteSpace(model.SupplierCode))
                    return Json(new { success = false, message = "Supplier is required." });

                if (model.Details == null || !model.Details.Any())
                    return Json(new { success = false, message = "Please add at least one detail row before saving." });

                foreach (var item in model.Details)
                {
                    if (string.IsNullOrWhiteSpace(item.ContainerNo))
                        return Json(new { success = false, message = "Container No is required for all items." });

                    if (string.IsNullOrWhiteSpace(item.ItemCode))
                        return Json(new { success = false, message = "Item Code is required for all items." });

                    if (item.Qty <= 0)
                        return Json(new { success = false, message = "Quantity must be greater than 0 for all items." });
                }

                int headerId;
                string invoiceNumber;
                var sequenceNumbers = new List<string>();

                using var transaction = await _context.Database.BeginTransactionAsync();

                try
                {
                    if (model.Id > 0)
                    {
                        var existingHeader = await _context.AccessoriesHeaders
                            .Include(h => h.Details)
                            .FirstOrDefaultAsync(h => h.Id == model.Id);

                        if (existingHeader == null)
                            return Json(new { success = false, message = "Record not found for update" });

                        // Cannot edit another factory's record
                        if (existingHeader.FactoryCode != loginFactoryCode)
                            return Json(new { success = false, message = "This record belongs to another factory." });

                        existingHeader.InvoiceNumber = model.InvoiceNumber;
                        existingHeader.InvoiceDate = model.InvoiceDate;
                        existingHeader.SupplierCode = model.SupplierCode;
                        existingHeader.FactoryCode = loginFactoryCode;   // stays locked
                        existingHeader.BuyerCode = model.BuyerCode ?? string.Empty;
                        existingHeader.ImpNo = model.ImpNo ?? string.Empty;
                        existingHeader.CusDecNo = model.CusDecNo ?? string.Empty;
                        existingHeader.ModifiedBy = CurrentUser;   // <-- who edited
                        existingHeader.LastUpdated = DateTime.Now;

                        // Existing rows (matched by Id) keep their original SequenceNumber -
                        // that's the number already printed on the physical barcode label.
                        // Only rows posted with Id == 0 are genuinely new and get the next
                        // free sequence number. A row the user removed in the UI (no longer
                        // present in model.Details) is deleted here.
                        var existingById = existingHeader.Details.ToDictionary(d => d.Id);
                        var postedExistingIds = new HashSet<int>(model.Details.Where(d => d.Id > 0).Select(d => d.Id));

                        var rowsToRemove = existingHeader.Details.Where(d => !postedExistingIds.Contains(d.Id)).ToList();
                        if (rowsToRemove.Count > 0)
                            _context.AccessoriesDetails.RemoveRange(rowsToRemove);

                        int? currentSequence = null;

                        foreach (var item in model.Details)
                        {
                            if (item.Id > 0 && existingById.TryGetValue(item.Id, out var existingDetail))
                            {
                                existingDetail.PONumber = item.PONumber ?? string.Empty;
                                existingDetail.BatchNo = item.BatchNo ?? string.Empty;
                                existingDetail.ContainerNo = item.ContainerNo;
                                existingDetail.ColorId = item.ColorId;
                                existingDetail.SizeId = item.SizeId;
                                existingDetail.ContainerId = item.ContainerId;
                                existingDetail.ItemCode = item.ItemCode;
                                existingDetail.ItemName = item.ItemName;
                                existingDetail.UOM = item.UOM;
                                existingDetail.Qty = item.Qty;
                                existingDetail.ModifiedBy = CurrentUser;
                                existingDetail.LastUpdated = DateTime.Now;

                                sequenceNumbers.Add(existingDetail.SequenceNumber);   // unchanged
                            }
                            else
                            {
                                currentSequence ??= await GetNextSequenceNumberForFactory(loginFactoryCode);

                                string sequenceNumber = GenerateUniqueSequenceNumber(loginFactoryCode, currentSequence.Value);
                                sequenceNumbers.Add(sequenceNumber);

                                existingHeader.Details.Add(new AccessoriesDetail
                                {
                                    PONumber = item.PONumber ?? string.Empty,
                                    BatchNo = item.BatchNo ?? string.Empty,
                                    ContainerNo = item.ContainerNo,
                                    ColorId = item.ColorId,
                                    SizeId = item.SizeId,
                                    ContainerId = item.ContainerId,
                                    ItemCode = item.ItemCode,
                                    ItemName = item.ItemName,
                                    UOM = item.UOM,
                                    Qty = item.Qty,
                                    SequenceNumber = sequenceNumber,
                                    ModifiedBy = CurrentUser,
                                    LastUpdated = DateTime.Now
                                });
                                currentSequence++;
                            }
                        }

                        await _context.SaveChangesAsync();
                        headerId = existingHeader.Id;
                        invoiceNumber = existingHeader.InvoiceNumber;
                    }
                    else
                    {
                        int nextSequenceNumber = await GetNextSequenceNumberForFactory(loginFactoryCode);

                        var header = new AccessoriesHeader
                        {
                            InvoiceNumber = model.InvoiceNumber,
                            InvoiceDate = model.InvoiceDate,
                            SupplierCode = model.SupplierCode,
                            FactoryCode = loginFactoryCode,          // from login
                            BuyerCode = model.BuyerCode ?? string.Empty,
                            ImpNo = model.ImpNo ?? string.Empty,
                            CusDecNo = model.CusDecNo ?? string.Empty,
                            CreatedBy = CurrentUser,
                            CreatedOn = DateTime.Now,
                            ModifiedBy = CurrentUser,
                            LastUpdated = DateTime.Now
                        };

                        int currentSequence = nextSequenceNumber;
                        foreach (var item in model.Details)
                        {
                            string sequenceNumber = GenerateUniqueSequenceNumber(loginFactoryCode, currentSequence);
                            sequenceNumbers.Add(sequenceNumber);

                            header.Details.Add(new AccessoriesDetail
                            {
                                PONumber = item.PONumber ?? string.Empty,
                                BatchNo = item.BatchNo ?? string.Empty,
                                ContainerNo = item.ContainerNo,
                                ColorId = item.ColorId,
                                SizeId = item.SizeId,
                                ContainerId = item.ContainerId,
                                ItemCode = item.ItemCode,
                                ItemName = item.ItemName,
                                UOM = item.UOM,
                                Qty = item.Qty,
                                SequenceNumber = sequenceNumber
                            });
                            currentSequence++;
                        }

                        _context.AccessoriesHeaders.Add(header);
                        await _context.SaveChangesAsync();
                        headerId = header.Id;
                        invoiceNumber = header.InvoiceNumber;
                    }

                    await transaction.CommitAsync();

                    return Json(new
                    {
                        success = true,
                        headerId,
                        invoiceNumber,
                        itemsCount = model.Details.Count,
                        sequenceNumbers,
                        message = model.Id > 0 ? "Accessories updated successfully!" : "Accessories saved successfully!"
                    });
                }
                catch (Exception)
                {
                    await transaction.RollbackAsync();
                    throw;
                }
            }
            catch (DbUpdateException dbEx) when (IsUniqueViolation(dbEx))
            {
                // The UNIQUE index on AccessoriesDetails.SequenceNumber rejected a
                // duplicate R-Number. With the range-lock in place this should be
                // unreachable, but if it ever happens we fail loudly instead of
                // saving a duplicate. The user can simply save again.
                _logger.LogError(dbEx,
                    "Duplicate R-Number blocked while saving accessories. HeaderId: {Id}, InvoiceNumber: {InvoiceNumber}",
                    model?.Id, model?.InvoiceNumber);
                return Json(new
                {
                    success = false,
                    message = "Could not save: the generated R-Number clashed with an existing one " +
                              "(another save happened at the same moment). Nothing was saved - please click Save again."
                });
            }
            catch (DbUpdateException dbEx)
            {
                _logger.LogError(dbEx, "Database error while saving accessories");
                var innerException = dbEx.InnerException?.Message ?? dbEx.Message;
                return Json(new { success = false, message = $"Database error: {innerException}" });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error saving accessories. HeaderId: {Id}, InvoiceNumber: {InvoiceNumber}, DetailsCount: {Count}",
                    model?.Id, model?.InvoiceNumber, model?.Details?.Count ?? -1);
                return Json(new { success = false, message = ex.Message + (ex.InnerException != null ? " | " + ex.InnerException.Message : "") });
            }
        }

        // ==================================================
        // GET: header + details for barcodes (factory checked)
        // ==================================================
        [HttpGet]
        public async Task<IActionResult> GetAccessoriesDetails(int id)
        {
            var factoryCode = CurrentFactoryCode;
            if (string.IsNullOrEmpty(factoryCode))
                return Json(new { success = false, message = "Session expired. Please login again." });

            try
            {
                var header = await _context.AccessoriesHeaders
                    .Include(h => h.Details)
                    .FirstOrDefaultAsync(h => h.Id == id);

                if (header == null)
                    return Json(new { success = false, message = "Accessories record not found" });

                if (header.FactoryCode != factoryCode)
                    return Json(new { success = false, message = "This record belongs to another factory." });

                var supplier = await _context.Supplier.FirstOrDefaultAsync(s => s.SCode == header.SupplierCode);
                var factory = await _context.Factory.FirstOrDefaultAsync(f => f.FactoryCode == header.FactoryCode);
                var buyer = await _context.Buyer.FirstOrDefaultAsync(b => b.BCode == header.BuyerCode);

                var items = new List<AccessoriesDetailBarcodeItem>();

                // Split-off child rows ("<parent>-1", "<parent>-2", ...) share this
                // HeaderId but are created later on the Issuing > Split screen - they
                // are not part of the original invoice, so the invoice screen
                // (details list + barcode print) shows only the original rows.
                foreach (var detail in header.Details.Where(d =>
                             string.IsNullOrEmpty(d.SequenceNumber) || !d.SequenceNumber.Contains('-')))
                {
                    string colorName = "";
                    if (detail.ColorId.HasValue)
                    {
                        var color = await _context.ColorMasters.FirstOrDefaultAsync(c => c.ColorId == detail.ColorId.Value);
                        colorName = color?.ColorName ?? "";
                    }

                    string sizeName = "";
                    if (detail.SizeId.HasValue)
                    {
                        var size = await _context.SizeMasters.FirstOrDefaultAsync(s => s.SizeID == detail.SizeId.Value);
                        sizeName = size?.SizeCode ?? "";
                    }

                    string containerTypeName = "";
                    if (detail.ContainerId.HasValue)
                    {
                        var container = await _context.ContainerMasters.FirstOrDefaultAsync(c => c.ContainerId == detail.ContainerId.Value);
                        containerTypeName = container?.ContainerType ?? "";
                    }

                    items.Add(new AccessoriesDetailBarcodeItem
                    {
                        Id = detail.Id,
                        HeaderId = detail.HeaderId,
                        SequenceNumber = detail.SequenceNumber,
                        PONumber = detail.PONumber,
                        BatchNo = detail.BatchNo,
                        ContainerNo = detail.ContainerNo,
                        ColorName = colorName,
                        SizeName = sizeName,
                        ContainerTypeName = containerTypeName,
                        ItemCode = detail.ItemCode,
                        ItemName = detail.ItemName,
                        UOM = detail.UOM,
                        Qty = detail.Qty
                    });
                }

                var result = new AccessoriesBarcodeViewModel
                {
                    Id = header.Id,
                    InvoiceNumber = header.InvoiceNumber,
                    InvoiceDate = header.InvoiceDate.ToString("dd-MM-yyyy"),
                    SupplierCode = header.SupplierCode,
                    SupplierName = supplier?.SName ?? header.SupplierCode,
                    FactoryCode = header.FactoryCode,
                    FactoryName = factory?.FactoryName ?? header.FactoryCode,
                    BuyerCode = header.BuyerCode,
                    BuyerName = buyer?.BName ?? header.BuyerCode,
                    ImpNo = header.ImpNo,
                    CusDecNo = header.CusDecNo,
                    Items = items
                };

                return Json(new { success = true, data = result });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Error getting accessories details for ID: {id}");
                return Json(new { success = false, message = ex.Message });
            }
        }

        // ==================================================
        // GET: export ONE invoice's details to Excel (factory checked)
        // ==================================================
        [HttpGet]
        public async Task<IActionResult> ExportInvoiceToExcel(int id)
        {
            var factoryCode = CurrentFactoryCode;
            if (string.IsNullOrEmpty(factoryCode))
                return BadRequest(new { message = "Session expired. Please login again." });

            var header = await _context.AccessoriesHeaders
                .Include(h => h.Details)
                .AsNoTracking()
                .FirstOrDefaultAsync(h => h.Id == id);

            if (header == null)
                return NotFound(new { message = "Accessories record not found" });

            if (header.FactoryCode != factoryCode)
                return Forbid();

            var supplier = await _context.Supplier.FirstOrDefaultAsync(s => s.SCode == header.SupplierCode);
            var buyer = await _context.Buyer.FirstOrDefaultAsync(b => b.BCode == header.BuyerCode);

            var details = new List<(AccessoriesDetail Detail, string ColorName, string SizeName, string ContainerTypeName)>();
            foreach (var d in header.Details)
            {
                string colorName = "", sizeName = "", containerTypeName = "";

                if (d.ColorId.HasValue)
                {
                    var color = await _context.ColorMasters.FirstOrDefaultAsync(c => c.ColorId == d.ColorId.Value);
                    colorName = color?.ColorName ?? "";
                }
                if (d.SizeId.HasValue)
                {
                    var size = await _context.SizeMasters.FirstOrDefaultAsync(s => s.SizeID == d.SizeId.Value);
                    sizeName = size?.SizeCode ?? "";
                }
                if (d.ContainerId.HasValue)
                {
                    var container = await _context.ContainerMasters.FirstOrDefaultAsync(c => c.ContainerId == d.ContainerId.Value);
                    containerTypeName = container?.ContainerType ?? "";
                }

                details.Add((d, colorName, sizeName, containerTypeName));
            }

            ExcelPackage.LicenseContext = LicenseContext.NonCommercial;

            using (var package = new ExcelPackage())
            {
                var worksheet = package.Workbook.Worksheets.Add("Invoice");

                worksheet.Cells[1, 1].Value = $"Invoice {header.InvoiceNumber} - Generated on {DateTime.Now:dd-MM-yyyy HH:mm}";
                worksheet.Cells[1, 1, 1, 11].Merge = true;
                worksheet.Cells[1, 1].Style.Font.Bold = true;
                worksheet.Cells[1, 1].Style.Font.Size = 14;
                worksheet.Cells[1, 1].Style.HorizontalAlignment = OfficeOpenXml.Style.ExcelHorizontalAlignment.Center;

                worksheet.Cells[2, 1].Value = "Invoice Date:";
                worksheet.Cells[2, 2].Value = header.InvoiceDate.ToString("dd-MM-yyyy");
                worksheet.Cells[2, 4].Value = "Supplier:";
                worksheet.Cells[2, 5].Value = supplier?.SName ?? header.SupplierCode;
                worksheet.Cells[2, 7].Value = "Buyer:";
                worksheet.Cells[2, 8].Value = buyer?.BName ?? header.BuyerCode;
                worksheet.Cells[3, 1].Value = "IMP No:";
                worksheet.Cells[3, 2].Value = header.ImpNo ?? "";
                worksheet.Cells[3, 4].Value = "CUSDEC No:";
                worksheet.Cells[3, 5].Value = header.CusDecNo ?? "";
                using (var range = worksheet.Cells[2, 1, 3, 8])
                {
                    range.Style.Font.Bold = true;
                }

                worksheet.Cells[5, 1].Value = "Seq. No";
                worksheet.Cells[5, 2].Value = "Batch No";
                worksheet.Cells[5, 3].Value = "Container No";
                worksheet.Cells[5, 4].Value = "PO Number";
                worksheet.Cells[5, 5].Value = "Colour";
                worksheet.Cells[5, 6].Value = "Container Type";
                worksheet.Cells[5, 7].Value = "Size";
                worksheet.Cells[5, 8].Value = "Item Code";
                worksheet.Cells[5, 9].Value = "Item Name";
                worksheet.Cells[5, 10].Value = "UOM";
                worksheet.Cells[5, 11].Value = "Quantity";

                using (var range = worksheet.Cells[5, 1, 5, 11])
                {
                    range.Style.Font.Bold = true;
                    range.Style.Fill.PatternType = OfficeOpenXml.Style.ExcelFillStyle.Solid;
                    range.Style.Fill.BackgroundColor.SetColor(System.Drawing.Color.LightGray);
                }

                int row = 6;
                foreach (var (d, colorName, sizeName, containerTypeName) in details)
                {
                    worksheet.Cells[row, 1].Value = d.SequenceNumber;
                    worksheet.Cells[row, 2].Value = d.BatchNo;
                    worksheet.Cells[row, 3].Value = d.ContainerNo;
                    worksheet.Cells[row, 4].Value = d.PONumber ?? "";
                    worksheet.Cells[row, 5].Value = colorName;
                    worksheet.Cells[row, 6].Value = containerTypeName;
                    worksheet.Cells[row, 7].Value = sizeName;
                    worksheet.Cells[row, 8].Value = d.ItemCode;
                    worksheet.Cells[row, 9].Value = d.ItemName ?? "";
                    worksheet.Cells[row, 10].Value = d.UOM ?? "";
                    worksheet.Cells[row, 11].Value = d.Qty;
                    row++;
                }

                worksheet.Cells[1, 1, row - 1, 11].AutoFitColumns();

                var stream = new MemoryStream();
                package.SaveAs(stream);
                stream.Position = 0;
                string fileName = $"Invoice_{header.InvoiceNumber}_{DateTime.Now:yyyyMMdd_HHmmss}.xlsx";
                return File(stream, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fileName);
            }
        }

        // ==================================================
        // GET: single detail for barcode (factory checked)
        // ==================================================
        [HttpGet]
        public async Task<IActionResult> GetAccessoriesDetailItem(int id)
        {
            var factoryCode = CurrentFactoryCode;
            if (string.IsNullOrEmpty(factoryCode))
                return Json(new { success = false, message = "Session expired. Please login again." });

            try
            {
                var detail = await _context.AccessoriesDetails
                    .Include(d => d.Header)
                    .FirstOrDefaultAsync(d => d.Id == id);

                if (detail == null)
                    return Json(new { success = false, message = "Item not found" });

                var header = detail.Header;

                if (header == null || header.FactoryCode != factoryCode)
                    return Json(new { success = false, message = "This record belongs to another factory." });

                var supplier = await _context.Supplier.FirstOrDefaultAsync(s => s.SCode == header.SupplierCode);
                var factory = await _context.Factory.FirstOrDefaultAsync(f => f.FactoryCode == header.FactoryCode);
                var buyer = await _context.Buyer.FirstOrDefaultAsync(b => b.BCode == header.BuyerCode);

                string colorName = "", sizeName = "", containerTypeName = "";

                if (detail.ColorId.HasValue)
                {
                    var color = await _context.ColorMasters.FirstOrDefaultAsync(c => c.ColorId == detail.ColorId.Value);
                    colorName = color?.ColorName ?? "";
                }
                if (detail.SizeId.HasValue)
                {
                    var size = await _context.SizeMasters.FirstOrDefaultAsync(s => s.SizeID == detail.SizeId.Value);
                    sizeName = size?.SizeCode ?? "";
                }
                if (detail.ContainerId.HasValue)
                {
                    var container = await _context.ContainerMasters.FirstOrDefaultAsync(c => c.ContainerId == detail.ContainerId.Value);
                    containerTypeName = container?.ContainerType ?? "";
                }

                var result = new
                {
                    id = detail.Id,
                    headerId = header.Id,
                    invoiceNumber = header.InvoiceNumber,
                    invoiceDate = header.InvoiceDate.ToString("dd-MM-yyyy"),
                    supplierCode = header.SupplierCode,
                    supplierName = supplier?.SName ?? "",
                    factoryCode = header.FactoryCode,
                    factoryName = factory?.FactoryName ?? "",
                    buyerCode = header.BuyerCode,
                    buyerName = buyer?.BName ?? "",
                    impNo = header.ImpNo,
                    cusDecNo = header.CusDecNo,
                    sequenceNumber = detail.SequenceNumber,
                    poNumber = detail.PONumber,
                    batchNo = detail.BatchNo,
                    containerNo = detail.ContainerNo,
                    colorName,
                    sizeName,
                    containerTypeName,
                    itemCode = detail.ItemCode,
                    itemName = detail.ItemName,
                    uom = detail.UOM,
                    qty = detail.Qty
                };

                return Json(new { success = true, data = result });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Error getting accessories detail item for ID: {id}");
                return Json(new { success = false, message = ex.Message });
            }
        }

        // ==================================================
        // GET: Container numbers already used in the DB for a given
        // prefix, so the "Count" auto-increment can skip them.
        // ==================================================
        [HttpGet]
        public async Task<IActionResult> GetUsedContainerNumbers(string prefix)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(prefix))
                    return Json(new { success = true, data = new List<string>() });

                var used = await _context.AccessoriesDetails
                    .Where(d => d.ContainerNo.StartsWith(prefix))
                    .Select(d => d.ContainerNo)
                    .ToListAsync();

                return Json(new { success = true, data = used });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Error getting used container numbers for prefix: {prefix}");
                return Json(new { success = false, message = ex.Message });
            }
        }

        // ==================================================
        // GET: Item details by ItemCode
        // ==================================================
        [HttpGet]
        public async Task<IActionResult> GetItemDetails(string itemCode)
        {
            try
            {
                var item = await _context.ItemMaster
                    .Where(i => i.ItemCode == itemCode && i.ActiveStatus == true)
                    .Select(i => new { i.ItemCode, i.ItemName, i.UOM, i.Description })
                    .FirstOrDefaultAsync();

                if (item == null)
                    return Json(new { success = false, message = "Item not found" });

                return Json(new { success = true, data = item });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Error getting item details for code: {itemCode}");
                return Json(new { success = false, message = ex.Message });
            }
        }

        // ==================================================
        // GET: Auto-suggest  ("factory" -> login factory only)
        // ==================================================
        [HttpGet]
        public async Task<IActionResult> AutoSuggest(string type, string term)
        {
            var loginFactoryCode = CurrentFactoryCode;
            if (string.IsNullOrEmpty(loginFactoryCode))
                return Json(new { success = false, message = "Session expired. Please login again." });

            try
            {
                bool noTerm = string.IsNullOrWhiteSpace(term);
                term = noTerm ? "" : term.ToLower().Trim();

                object result;

                switch (type?.ToLower())
                {
                    case "supplier":
                        result = await _context.Supplier
                            .Where(s => noTerm || s.SCode.ToLower().Contains(term) || s.SName.ToLower().Contains(term))
                            .OrderBy(s => s.SName)
                            .Select(s => new { value = s.SCode, text = $"{s.SCode} - {s.SName}", code = s.SCode, name = s.SName })
                            .ToListAsync();
                        break;

                    case "factory":
                        // ONLY the logged-in factory - never any other
                        result = await _context.Factory
                            .Where(f => f.FactoryCode == loginFactoryCode)
                            .Select(f => new { value = f.FactoryCode, text = $"{f.FactoryCode} - {f.FactoryName}", code = f.FactoryCode, name = f.FactoryName })
                            .ToListAsync();
                        break;

                    case "buyer":
                        result = await _context.Buyer
                            .Where(b => noTerm || b.BCode.ToLower().Contains(term) || b.BName.ToLower().Contains(term))
                            .OrderBy(b => b.BName)
                            .Select(b => new { value = b.BCode, text = $"{b.BCode} - {b.BName}", code = b.BCode, name = b.BName })
                            .ToListAsync();
                        break;

                    case "color":
                        result = await _context.ColorMasters
                            .Where(c => noTerm || c.ColorName.ToLower().Contains(term))
                            .OrderBy(c => c.ColorName)
                            .Select(c => new { value = c.ColorId.ToString(), text = c.ColorName, name = c.ColorName })
                            .ToListAsync();
                        break;

                    case "size":
                        result = await _context.SizeMasters
                            .Where(s => noTerm || s.SizeCode.ToLower().Contains(term))
                            .OrderBy(s => s.SizeID)
                            .Select(s => new { value = s.SizeID.ToString(), text = s.SizeCode, name = s.SizeCode })
                            .ToListAsync();
                        break;

                    case "container":
                        result = await _context.ContainerMasters
                            .Where(c => noTerm || c.ContainerType.ToLower().Contains(term))
                            .OrderBy(c => c.ContainerType)
                            .Select(c => new { value = c.ContainerId.ToString(), text = c.ContainerType, name = c.ContainerType })
                            .ToListAsync();
                        break;

                    case "item":
                        result = await _context.ItemMaster
                            .Where(i => i.ActiveStatus == true &&
                                       (noTerm || i.ItemCode.ToLower().Contains(term) || i.ItemName.ToLower().Contains(term)))
                            .OrderBy(i => i.ItemName)
                            .Select(i => new { value = i.ItemCode, text = $"{i.ItemCode} - {i.ItemName}", code = i.ItemCode, name = i.ItemName })
                            .ToListAsync();
                        break;

                    default:
                        return Json(new { success = true, data = new List<object>() });
                }

                return Json(new { success = true, data = result });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Error in AutoSuggest for type: {type}, term: {term}");
                return Json(new { success = false, message = ex.Message });
            }
        }

        // ==================================================
        // POST: Delete header (factory checked)
        // ==================================================
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Delete(int id)
        {
            var factoryCode = CurrentFactoryCode;
            if (string.IsNullOrEmpty(factoryCode))
                return Json(new { success = false, message = "Session expired. Please login again." });

            try
            {
                var header = await _context.AccessoriesHeaders
                    .Include(h => h.Details)
                    .FirstOrDefaultAsync(h => h.Id == id);

                if (header == null)
                    return Json(new { success = false, message = "Record not found" });

                if (header.FactoryCode != factoryCode)
                    return Json(new { success = false, message = "This record belongs to another factory." });

                _context.AccessoriesDetails.RemoveRange(header.Details);
                _context.AccessoriesHeaders.Remove(header);
                await _context.SaveChangesAsync();

                return Json(new { success = true, message = "Accessories record deleted successfully" });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Error deleting accessories for ID: {id}");
                return Json(new { success = false, message = ex.Message });
            }
        }

        // Next R-Number / Sequence No for this factory.
        //
        // MUST be called inside the same transaction that persists the new rows.
        // It takes MAX(numeric part) over EVERY existing ACC<factory>####### value
        // (not "the last row by Id") and takes an UPDLOCK/HOLDLOCK range lock so
        // two concurrent saves can never be handed the same number. There is also
        // a UNIQUE index on AccessoriesDetails.SequenceNumber as a hard backstop.
        //
        // No silent "return 1" fallback any more - an empty table legitimately
        // starts at 1; anything else that can't be read is a real error and throws.
        private async Task<int> GetNextSequenceNumberForFactory(string factoryCode)
        {
            if (string.IsNullOrWhiteSpace(factoryCode))
                throw new InvalidOperationException("Cannot generate an R-Number without a factory code.");

            string prefix = $"ACC{factoryCode}";
            int prefixLen = prefix.Length;
            string likePattern = prefix + "%";

            // Rows whose part after the prefix is not all-digits (legacy/imported/
            // mangled values, or an ambiguous shorter factory-code prefix) are
            // excluded so they can't corrupt the counter.
            long maxNumber = await _context.Database
                .SqlQuery<long>($"SELECT ISNULL(MAX(TRY_CONVERT(bigint, SUBSTRING(SequenceNumber, {prefixLen} + 1, 50))), CAST(0 AS bigint)) AS [Value] FROM dbo.AccessoriesDetails WITH (UPDLOCK, HOLDLOCK) WHERE SequenceNumber LIKE {likePattern} AND LEN(SequenceNumber) > {prefixLen} AND SUBSTRING(SequenceNumber, {prefixLen} + 1, 50) NOT LIKE '%[^0-9]%'")
                .SingleAsync();

            return checked((int)(maxNumber + 1));
        }

        private string GenerateUniqueSequenceNumber(string factoryCode, int sequenceNumber)
        {
            return $"ACC{factoryCode}{sequenceNumber:D7}";
        }

        // True when an EF save failed because of a duplicate-key / unique-index
        // violation (SQL Server error 2601 or 2627).
        private static bool IsUniqueViolation(DbUpdateException ex)
        {
            for (Exception e = ex; e != null; e = e.InnerException)
            {
                if (e is Microsoft.Data.SqlClient.SqlException sql &&
                    (sql.Number == 2601 || sql.Number == 2627))
                    return true;
            }
            return false;
        }
    }
}
