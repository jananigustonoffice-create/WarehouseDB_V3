using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using StoresManagementSystem.Data;
using StoresManagementSystem.Models;
using OfficeOpenXml;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace StoresManagementSystem.Controllers
{
    [Authorize] // user must be logged in -> FactoryCode claim always available
    public class InvoiceController : Controller
    {
        private readonly StoresDbContext _context;

        public InvoiceController(StoresDbContext context)
        {
            _context = context;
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

        // ==============================================
        // GET: Invoice  -> ONLY the login factory's data
        // ==============================================
        public async Task<IActionResult> Index()
        {
            var factoryCode = CurrentFactoryCode;

            if (string.IsNullOrEmpty(factoryCode))
                return RedirectToAction("Index", "Login");

            try
            {
                // Last 20 invoices OF THE LOGGED-IN FACTORY ONLY
                var invoices = await _context.InvoiceDetails
                    .Include(i => i.Supplier)
                    .Include(i => i.Factory)
                    .Include(i => i.Buyer)
                    .Where(i => i.FactoryCode == factoryCode)   // <-- FILTER
                    .OrderByDescending(i => i.InvoiceDate)
                    .ThenByDescending(i => i.InvoiceID)
                    .Take(20)
                    .ToListAsync();

                var invoiceViewModels = new List<InvoiceViewModel>();
                foreach (var invoice in invoices)
                {
                    var totalQuantity = await _context.InvoiceItemDetails
                        .Where(ii => ii.InvoiceID == invoice.InvoiceID)
                        .SumAsync(ii => ii.QtyMTS ?? 0);

                    invoiceViewModels.Add(new InvoiceViewModel
                    {
                        InvoiceID = invoice.InvoiceID,
                        InvoiceNumber = invoice.InvoiceNumber,
                        InvoiceDate = invoice.InvoiceDate,
                        Supplier = invoice.Supplier?.SName ?? "",
                        Factory = invoice.Factory?.FactoryName ?? "",
                        Buyer = invoice.Buyer?.BName ?? "",
                        TotalQuantity = totalQuantity,
                        CreatedBy = invoice.CreatedBy,
                        ModifiedBy = invoice.ModifiedBy
                    });
                }

                // Suppliers
                ViewBag.Suppliers = await _context.Supplier
                    .Select(s => new { s.SCode, s.SName })
                    .ToListAsync();

                // Factories -> ONLY the logged-in factory
                var factories = await _context.Factory
                    .Where(f => f.FactoryCode == factoryCode)   // <-- FILTER
                    .Select(f => new { f.FactoryCode, f.FactoryName })
                    .ToListAsync();

                ViewBag.Factories = factories;
                ViewBag.CurrentFactoryCode = factoryCode;
                ViewBag.CurrentFactoryName = factories.FirstOrDefault()?.FactoryName ?? factoryCode;

                // Items
                ViewBag.Items = await _context.ItemMaster
                    .Where(i => i.ActiveStatus)
                    .Select(i => new { i.ItemID, i.ItemCode, i.ItemName, i.UOM, i.Description, i.Color })
                    .ToListAsync();

                // Buyers
                ViewBag.Buyers = await _context.Buyer
                    .Select(b => new { b.BCode, b.BName })
                    .ToListAsync();

                // Colors
                ViewBag.Colors = await _context.ColorMasters
                    .Where(c => c.IsActive)
                    .Select(c => new { c.ColorId, c.ColorCode, c.ColorName, c.ShortName })
                    .OrderBy(c => c.ColorName)
                    .ToListAsync();

                return View(invoiceViewModels);
            }
            catch (Exception ex)
            {
                ViewBag.Error = "Error loading invoice data: " + ex.Message;
                ViewBag.Suppliers = new List<object>();
                ViewBag.Factories = new List<object>();
                ViewBag.Items = new List<object>();
                ViewBag.Buyers = new List<object>();
                ViewBag.Colors = new List<object>();
                ViewBag.CurrentFactoryCode = factoryCode;
                ViewBag.CurrentFactoryName = factoryCode;
                return View(new List<InvoiceViewModel>());
            }
        }

        // ==============================================
        // GET: LookupBarcodeInvoice - search box on the invoice list: given a
        // roll's barcode/sequence number, find which invoice (in the current
        // factory) it belongs to. Mirrors AccessoriesController's version.
        // ==============================================
        [HttpGet]
        public async Task<IActionResult> LookupBarcodeInvoice(string barcode)
        {
            if (string.IsNullOrWhiteSpace(barcode))
                return Json(new { success = false, message = "Enter a barcode / sequence number." });

            var factoryCode = CurrentFactoryCode;
            var term = barcode.Trim();

            var item = await _context.InvoiceItemDetails
                .Include(i => i.Invoice)
                .FirstOrDefaultAsync(i => i.SequenceNumber == term && i.Invoice.FactoryCode == factoryCode);

            if (item?.Invoice == null)
            {
                return Json(new { success = false, message = $"No invoice found for barcode '{term}'." });
            }

            return Json(new
            {
                success = true,
                invoiceId = item.Invoice.InvoiceID,
                invoiceNumber = item.Invoice.InvoiceNumber,
                rollNumber = item.RollNumber
            });
        }

        // ==============================================
        // GET: invoice details (factory checked)
        // ==============================================
        [HttpGet]
        public async Task<IActionResult> GetInvoiceDetails(int id)
        {
            var factoryCode = CurrentFactoryCode;
            if (string.IsNullOrEmpty(factoryCode))
                return BadRequest(new { message = "Session expired. Please login again." });

            try
            {
                var invoice = await _context.InvoiceDetails
                    .Include(i => i.Supplier)
                    .Include(i => i.Factory)
                    .Include(i => i.Buyer)
                    .FirstOrDefaultAsync(i => i.InvoiceID == id);

                if (invoice == null)
                    return NotFound(new { message = "Invoice not found" });

                // Cannot view another factory's invoice
                if (invoice.FactoryCode != factoryCode)
                    return Forbid();

                // Split-off child rolls ("<parent>-1", "<parent>-2", ...) belong to
                // the same InvoiceID but are NOT part of the original invoice - they
                // are created later on the Issuing > Split screen. The invoice screen
                // (details list + barcode print) shows only the original rolls.
                var items = await _context.InvoiceItemDetails
                    .Include(ii => ii.Item)
                    .Where(ii => ii.InvoiceID == id
                                 && ii.Status != "Split"
                                 && (ii.SequenceNumber == null || !ii.SequenceNumber.Contains("-")))
                    .ToListAsync();

                return Ok(new
                {
                    invoice = new
                    {
                        invoiceID = invoice.InvoiceID,
                        invoiceNumber = invoice.InvoiceNumber,
                        invoiceDate = invoice.InvoiceDate.ToString("yyyy-MM-dd"),
                        supplier = invoice.Supplier?.SName ?? "",
                        factory = invoice.Factory?.FactoryName ?? "",
                        factoryCode = invoice.FactoryCode ?? "",
                        buyer = invoice.Buyer?.BName ?? "",
                        impNo = invoice.IMPNo ?? "",
                        cusdecNo = invoice.CUSDECNo ?? "",
                        createdBy = invoice.CreatedBy,
                        createdOn = invoice.CreatedAt,
                        modifiedBy = invoice.ModifiedBy,
                        lastUpdated = invoice.UpdatedAt
                    },
                    items = items.Select(item => new
                    {
                        invoiceItemID = item.InvoiceItemID,
                        poNumber = item.PONumber ?? "",
                        quality = item.Quality ?? "",
                        colour = item.Colour ?? "",
                        rollNumber = item.RollNumber ?? "",
                        lotNo = item.LotNo ?? "",
                        quantity = item.QtyMTS ?? 0,
                        qtyMTS = item.QtyMTS ?? 0,
                        uom = item.Item?.UOM ?? "",
                        cutWidth = item.CutWidth ?? 0,
                        netWeightKG = item.NetWeightKG ?? 0,
                        gsm = item.GSM ?? 0,
                        itemCode = item.Item?.ItemCode ?? "",
                        itemName = item.Item?.ItemName ?? "",
                        itemDescription = item.Item?.Description ?? "",
                        description = item.Item?.Description ?? "",
                        sequenceNumber = item.SequenceNumber ?? ""
                    }).ToList()
                });
            }
            catch (Exception ex)
            {
                return BadRequest(new { message = "Error loading invoice details", error = ex.Message });
            }
        }

        // ==============================================
        // GET: export ONE invoice's details to Excel (factory checked)
        // ==============================================
        [HttpGet]
        public async Task<IActionResult> ExportInvoiceToExcel(int id)
        {
            var factoryCode = CurrentFactoryCode;
            if (string.IsNullOrEmpty(factoryCode))
                return BadRequest(new { message = "Session expired. Please login again." });

            var invoice = await _context.InvoiceDetails
                .Include(i => i.Supplier)
                .Include(i => i.Factory)
                .Include(i => i.Buyer)
                .AsNoTracking()
                .FirstOrDefaultAsync(i => i.InvoiceID == id);

            if (invoice == null)
                return NotFound(new { message = "Invoice not found" });

            if (invoice.FactoryCode != factoryCode)
                return Forbid();

            var items = await _context.InvoiceItemDetails
                .Include(ii => ii.Item)
                .Where(ii => ii.InvoiceID == id)
                .AsNoTracking()
                .ToListAsync();

            ExcelPackage.LicenseContext = LicenseContext.NonCommercial;

            using (var package = new ExcelPackage())
            {
                var worksheet = package.Workbook.Worksheets.Add("Invoice");

                worksheet.Cells[1, 1].Value = $"Invoice {invoice.InvoiceNumber} - Generated on {DateTime.Now:dd-MM-yyyy HH:mm}";
                worksheet.Cells[1, 1, 1, 10].Merge = true;
                worksheet.Cells[1, 1].Style.Font.Bold = true;
                worksheet.Cells[1, 1].Style.Font.Size = 14;
                worksheet.Cells[1, 1].Style.HorizontalAlignment = OfficeOpenXml.Style.ExcelHorizontalAlignment.Center;

                worksheet.Cells[2, 1].Value = "Invoice Date:";
                worksheet.Cells[2, 2].Value = invoice.InvoiceDate.ToString("dd-MM-yyyy");
                worksheet.Cells[2, 4].Value = "Supplier:";
                worksheet.Cells[2, 5].Value = invoice.Supplier?.SName ?? "";
                worksheet.Cells[2, 7].Value = "Buyer:";
                worksheet.Cells[2, 8].Value = invoice.Buyer?.BName ?? "";
                worksheet.Cells[3, 1].Value = "IMP No:";
                worksheet.Cells[3, 2].Value = invoice.IMPNo ?? "";
                worksheet.Cells[3, 4].Value = "CUSDEC No:";
                worksheet.Cells[3, 5].Value = invoice.CUSDECNo ?? "";
                using (var range = worksheet.Cells[2, 1, 3, 8])
                {
                    range.Style.Font.Bold = true;
                }

                worksheet.Cells[5, 1].Value = "Seq. No";
                worksheet.Cells[5, 2].Value = "Roll Number";
                worksheet.Cells[5, 3].Value = "Lot No";
                worksheet.Cells[5, 4].Value = "PO Number";
                worksheet.Cells[5, 5].Value = "Quality";
                worksheet.Cells[5, 6].Value = "Colour";
                worksheet.Cells[5, 7].Value = "Item Code";
                worksheet.Cells[5, 8].Value = "Item Name";
                worksheet.Cells[5, 9].Value = "UOM";
                worksheet.Cells[5, 10].Value = "Qty (MTS)";
                worksheet.Cells[5, 11].Value = "Cut Width";
                worksheet.Cells[5, 12].Value = "GSM";
                worksheet.Cells[5, 13].Value = "Net Weight (KG)";

                using (var range = worksheet.Cells[5, 1, 5, 13])
                {
                    range.Style.Font.Bold = true;
                    range.Style.Fill.PatternType = OfficeOpenXml.Style.ExcelFillStyle.Solid;
                    range.Style.Fill.BackgroundColor.SetColor(System.Drawing.Color.LightGray);
                }

                int row = 6;
                foreach (var item in items)
                {
                    worksheet.Cells[row, 1].Value = item.SequenceNumber ?? "";
                    worksheet.Cells[row, 2].Value = item.RollNumber ?? "";
                    worksheet.Cells[row, 3].Value = item.LotNo ?? "";
                    worksheet.Cells[row, 4].Value = item.PONumber ?? "";
                    worksheet.Cells[row, 5].Value = item.Quality ?? "";
                    worksheet.Cells[row, 6].Value = item.Colour ?? "";
                    worksheet.Cells[row, 7].Value = item.Item?.ItemCode ?? "";
                    worksheet.Cells[row, 8].Value = item.Item?.ItemName ?? "";
                    worksheet.Cells[row, 9].Value = item.Item?.UOM ?? "";
                    worksheet.Cells[row, 10].Value = item.QtyMTS ?? 0;
                    worksheet.Cells[row, 11].Value = item.CutWidth ?? 0;
                    worksheet.Cells[row, 12].Value = item.GSM ?? 0;
                    worksheet.Cells[row, 13].Value = item.NetWeightKG ?? 0;
                    row++;
                }

                worksheet.Cells[1, 1, row - 1, 13].AutoFitColumns();

                var stream = new MemoryStream();
                package.SaveAs(stream);
                stream.Position = 0;
                string fileName = $"Invoice_{invoice.InvoiceNumber}_{DateTime.Now:yyyyMMdd_HHmmss}.xlsx";
                return File(stream, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fileName);
            }
        }

        // ==============================================
        // GET: invoice header (factory checked)
        // ==============================================
        [HttpGet]
        public async Task<IActionResult> Get(int id)
        {
            var factoryCode = CurrentFactoryCode;
            if (string.IsNullOrEmpty(factoryCode))
                return BadRequest(new { message = "Session expired. Please login again." });

            var invoice = await _context.InvoiceDetails
                .Include(i => i.Supplier)
                .Include(i => i.Factory)
                .Include(i => i.Buyer)
                .FirstOrDefaultAsync(i => i.InvoiceID == id);

            if (invoice == null) return NotFound();
            if (invoice.FactoryCode != factoryCode) return Forbid();

            return Ok(new
            {
                invoiceID = invoice.InvoiceID,
                invoiceNumber = invoice.InvoiceNumber ?? "",
                sCode = invoice.SCode ?? "",
                factoryCode = invoice.FactoryCode ?? "",
                bCode = invoice.BCode ?? "",
                invoiceDate = invoice.InvoiceDate.ToString("yyyy-MM-dd"),
                storesArea = invoice.StoresArea ?? "Main",
                uom = invoice.UOM ?? "",
                impNo = invoice.IMPNo ?? "",
                cusdecNo = invoice.CUSDECNo ?? ""
            });
        }

        // ==============================================
        // GET: item for editing (factory checked)
        // ==============================================
        [HttpGet]
        public async Task<IActionResult> GetItem(int id)
        {
            var factoryCode = CurrentFactoryCode;
            if (string.IsNullOrEmpty(factoryCode))
                return BadRequest(new { message = "Session expired. Please login again." });

            var item = await _context.InvoiceItemDetails
                .Include(i => i.Item)
                .Include(i => i.Invoice)
                    .ThenInclude(inv => inv.Buyer)
                .FirstOrDefaultAsync(i => i.InvoiceItemID == id);

            if (item == null) return NotFound();

            // Cannot open an item belonging to another factory's invoice
            if (item.Invoice == null || item.Invoice.FactoryCode != factoryCode)
                return Forbid();

            return Ok(new
            {
                invoiceItemID = item.InvoiceItemID,
                invoiceID = item.InvoiceID,
                itemID = item.ItemID,
                itemCode = item.Item != null ? item.Item.ItemCode : "",
                itemName = item.Item != null ? item.Item.ItemName : "",
                itemUOM = item.Item != null ? item.Item.UOM : "",
                itemDescription = item.Item != null ? item.Item.Description : "",
                poNumber = item.PONumber ?? "",
                rollNumber = item.RollNumber ?? "",
                quality = item.Quality ?? "",
                colour = item.Colour ?? "",
                lotNo = item.LotNo ?? "",
                qtyMTS = item.QtyMTS,
                cutWidth = item.CutWidth,
                gsm = item.GSM,
                netWeightKG = item.NetWeightKG,
                sequenceNumber = item.SequenceNumber,
                invoiceNumber = item.Invoice != null ? item.Invoice.InvoiceNumber : "",
                sCode = item.Invoice != null ? item.Invoice.SCode : "",
                factoryCode = item.Invoice != null ? item.Invoice.FactoryCode : "",
                bCode = item.Invoice != null ? item.Invoice.BCode : "",
                invoiceDate = item.Invoice != null ? item.Invoice.InvoiceDate.ToString("yyyy-MM-dd") : DateTime.Now.ToString("yyyy-MM-dd"),
                storesArea = item.Invoice != null ? item.Invoice.StoresArea : "Main",
                uom = item.Invoice != null ? item.Invoice.UOM : "",
                impNo = item.Invoice != null ? item.Invoice.IMPNo : "",
                cusdecNo = item.Invoice != null ? item.Invoice.CUSDECNo : "",
                itemType = "Fabric",
                createdBy = item.CreatedBy,
                createdOn = item.CreatedAt,
                modifiedBy = item.ModifiedBy,
                lastUpdated = item.UpdatedAt
            });
        }

        // ==============================================
        // POST: SaveCombined -> factory forced from claim
        // ==============================================
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SaveCombined([FromForm] CombinedInvoiceModel model)
        {
            var loginFactoryCode = CurrentFactoryCode;

            if (string.IsNullOrEmpty(loginFactoryCode))
                return BadRequest(new { message = "Session expired. Please login again." });

            // Ignore whatever the browser posted - always use the login factory
            model.FactoryCode = loginFactoryCode;

            ModelState.Clear();

            if (string.IsNullOrEmpty(model.InvoiceNumber))
                ModelState.AddModelError("InvoiceNumber", "The Invoice Number field is required.");

            if (string.IsNullOrEmpty(model.SCode))
                ModelState.AddModelError("SCode", "The Supplier field is required.");

            if (model.InvoiceDate == default)
                ModelState.AddModelError("InvoiceDate", "The Invoice Date field is required.");

            switch (model.ItemType)
            {
                case "Fabric":
                    if (string.IsNullOrEmpty(model.FabricItemCode))
                        ModelState.AddModelError("FabricItemCode", "The Item field is required.");
                    break;
                case "Accessories":
                    if (string.IsNullOrEmpty(model.AccessoriesItemCode))
                        ModelState.AddModelError("AccessoriesItemCode", "The Item field is required.");
                    break;
                case "Thread":
                    if (string.IsNullOrEmpty(model.ThreadItemCode))
                        ModelState.AddModelError("ThreadItemCode", "The Item field is required.");
                    break;
            }

            if (model.ItemType == "Fabric" && !string.IsNullOrEmpty(model.RollData))
            {
                try
                {
                    var rollDataCheck = JsonSerializer.Deserialize<List<Models.RollData>>(model.RollData);
                    if (rollDataCheck == null || rollDataCheck.Count == 0)
                        ModelState.AddModelError("RollData", "At least one roll is required for Fabric items.");
                }
                catch (JsonException)
                {
                    ModelState.AddModelError("RollData", "Invalid roll data format.");
                }
            }

            if (!ModelState.IsValid)
            {
                var errors = ModelState.Values.SelectMany(v => v.Errors)
                                              .Select(e => e.ErrorMessage)
                                              .ToList();
                return BadRequest(new { message = "Validation failed", errors });
            }

            try
            {
                int invoiceId;
                var sequenceNumbers = new List<string>();

                // -------------------------------------------------------
                // STEP 1: Create or Update the Invoice header
                // -------------------------------------------------------
                if (model.InvoiceID > 0)
                {
                    var existingInvoice = await _context.InvoiceDetails.FindAsync(model.InvoiceID);
                    if (existingInvoice == null)
                        return NotFound(new { message = "Invoice not found" });

                    // Cannot edit another factory's invoice
                    if (existingInvoice.FactoryCode != loginFactoryCode)
                        return Forbid();

                    existingInvoice.InvoiceNumber = model.InvoiceNumber ?? "";
                    existingInvoice.SCode = model.SCode ?? "";
                    existingInvoice.FactoryCode = loginFactoryCode;   // stays locked
                    existingInvoice.BCode = model.BCode ?? "";
                    existingInvoice.InvoiceDate = model.InvoiceDate;
                    existingInvoice.StoresArea = model.StoresArea ?? "Main";
                    existingInvoice.UOM = model.UOM ?? "";
                    existingInvoice.IMPNo = model.IMPNo ?? "";
                    existingInvoice.CUSDECNo = model.CUSDECNo ?? "";
                    existingInvoice.UpdatedAt = DateTime.Now;
                    existingInvoice.ModifiedBy = CurrentUser;   // <-- who edited

                    _context.InvoiceDetails.Update(existingInvoice);
                    await _context.SaveChangesAsync();
                    invoiceId = existingInvoice.InvoiceID;
                }
                else
                {
                    // Reuse an existing invoice with the same Invoice Number (this factory)
                    // instead of creating a duplicate invoice row. This is what makes
                    // adding more rolls later APPEND to the original invoice - keeping the
                    // previously saved rolls and their already-printed sequence numbers
                    // untouched - rather than splitting them into a second, same-numbered
                    // invoice that only shows the newly added rolls.
                    var invoice = await _context.InvoiceDetails
                        .FirstOrDefaultAsync(i => i.InvoiceNumber == model.InvoiceNumber && i.FactoryCode == loginFactoryCode);

                    if (invoice != null)
                    {
                        invoice.SCode = model.SCode ?? invoice.SCode;
                        invoice.BCode = model.BCode ?? invoice.BCode;
                        invoice.InvoiceDate = model.InvoiceDate;
                        invoice.StoresArea = model.StoresArea ?? invoice.StoresArea;
                        invoice.UOM = model.UOM ?? invoice.UOM;
                        invoice.IMPNo = model.IMPNo ?? invoice.IMPNo;
                        invoice.CUSDECNo = model.CUSDECNo ?? invoice.CUSDECNo;
                        invoice.UpdatedAt = DateTime.Now;
                        invoice.ModifiedBy = CurrentUser;

                        _context.InvoiceDetails.Update(invoice);
                    }
                    else
                    {
                        invoice = new Invoice
                        {
                            InvoiceNumber = model.InvoiceNumber ?? "",
                            SCode = model.SCode ?? "",
                            FactoryCode = loginFactoryCode,               // from login
                            BCode = model.BCode ?? "",
                            InvoiceDate = model.InvoiceDate,
                            StoresArea = model.StoresArea ?? "Main",
                            UOM = model.UOM ?? "",
                            IMPNo = model.IMPNo ?? "",
                            CUSDECNo = model.CUSDECNo ?? "",
                            CreatedAt = DateTime.Now,
                            CreatedBy = CurrentUser,
                            ModifiedBy = CurrentUser
                        };

                        _context.InvoiceDetails.Add(invoice);
                    }

                    await _context.SaveChangesAsync();
                    invoiceId = invoice.InvoiceID;
                }

                // -------------------------------------------------------
                // STEP 2: Handle invoice items (roll rows)
                // -------------------------------------------------------
                if (!string.IsNullOrEmpty(model.RollData))
                {
                    var rollData = JsonSerializer.Deserialize<List<Models.RollData>>(model.RollData);

                    if (rollData == null || rollData.Count == 0)
                        return BadRequest(new { message = "No roll data found." });

                    // ---------- EDIT path ----------
                    if (model.InvoiceItemID > 0)
                    {
                        var existingItem = await _context.InvoiceItemDetails
                            .Include(i => i.Invoice)
                            .FirstOrDefaultAsync(i => i.InvoiceItemID == model.InvoiceItemID);

                        if (existingItem == null)
                            return NotFound(new { message = "Item not found" });

                        if (existingItem.Invoice == null || existingItem.Invoice.FactoryCode != loginFactoryCode)
                            return Forbid();

                        var firstRoll = rollData[0];

                        existingItem.PONumber = firstRoll.PONumber ?? existingItem.PONumber;
                        existingItem.Quality = firstRoll.Quality ?? existingItem.Quality;
                        existingItem.Colour = firstRoll.Colour ?? existingItem.Colour;
                        existingItem.RollNumber = firstRoll.RollNumber ?? existingItem.RollNumber;
                        existingItem.LotNo = firstRoll.LotNo ?? existingItem.LotNo;
                        existingItem.QtyMTS = firstRoll.QtyMTS ?? existingItem.QtyMTS;
                        existingItem.CutWidth = firstRoll.CutWidth ?? existingItem.CutWidth;
                        existingItem.GSM = firstRoll.GSM ?? existingItem.GSM;
                        existingItem.NetWeightKG = firstRoll.NetWeightKG ?? existingItem.NetWeightKG;
                        existingItem.UpdatedAt = DateTime.Now;
                        existingItem.ModifiedBy = CurrentUser;   // <-- who edited

                        if (!string.IsNullOrEmpty(firstRoll.ItemCode))
                        {
                            var itemMaster = await _context.ItemMaster
                                .FirstOrDefaultAsync(x => x.ItemCode == firstRoll.ItemCode);
                            if (itemMaster != null)
                                existingItem.ItemID = (int)itemMaster.ItemID;
                        }

                        _context.InvoiceItemDetails.Update(existingItem);
                        sequenceNumbers.Add(existingItem.SequenceNumber);
                    }
                    // ---------- CREATE path ----------
                    else
                    {
                        string factoryCode = loginFactoryCode;
                        string factoryPrefix = factoryCode.PadRight(3, '0').Substring(0, 3);

                        var lastSequence = await _context.InvoiceItemDetails
                            .Where(i => i.SequenceNumber.StartsWith(factoryPrefix))
                            .OrderByDescending(i => i.SequenceNumber)
                            .Select(i => i.SequenceNumber)
                            .FirstOrDefaultAsync();

                        int sequenceNumber = 1;

                        if (!string.IsNullOrEmpty(lastSequence))
                        {
                            string numericPart = lastSequence.Substring(factoryPrefix.Length);
                            if (int.TryParse(numericPart, out int lastNum))
                                sequenceNumber = lastNum + 1;
                        }

                        foreach (var roll in rollData)
                        {
                            string formattedSequence = GenerateFormattedSequence(factoryCode, sequenceNumber);

                            var rollItemMaster = await _context.ItemMaster
                                .FirstOrDefaultAsync(x => x.ItemCode == roll.ItemCode);

                            if (rollItemMaster == null)
                                return BadRequest(new { message = $"Item code '{roll.ItemCode}' not found in Item Master." });

                            var invoiceItem = new InvoiceItem
                            {
                                InvoiceID = invoiceId,
                                ItemID = (int)rollItemMaster.ItemID,
                                PONumber = roll.PONumber,
                                Quality = roll.Quality,
                                Colour = roll.Colour,
                                RollNumber = roll.RollNumber ?? "",
                                LotNo = roll.LotNo ?? "",
                                QtyMTS = roll.QtyMTS,
                                CutWidth = roll.CutWidth,
                                GSM = roll.GSM,
                                NetWeightKG = roll.NetWeightKG,
                                SequenceNumber = formattedSequence,
                                Status = "Pending",
                                CreatedAt = DateTime.Now,
                                CreatedBy = CurrentUser,
                                ModifiedBy = CurrentUser
                            };

                            _context.InvoiceItemDetails.Add(invoiceItem);
                            sequenceNumbers.Add(formattedSequence);
                            sequenceNumber++;
                        }
                    }

                    await _context.SaveChangesAsync();
                }

                return Ok(new { success = true, invoiceID = invoiceId, sequenceNumbers });
            }
            catch (Exception ex)
            {
                return BadRequest(new { message = "Error saving combined data", error = ex.Message });
            }
        }

        // ==============================================
        // POST: Edit Invoice -> update the header and ALL its rolls in one save
        // (factory checked). Only existing rolls are updated (matched by
        // InvoiceItemID); sequence numbers / barcodes are never changed. Rolls with
        // InvoiceItemID = 0 are new and get new sequence numbers.
        // ==============================================
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> UpdateInvoiceWithRolls([FromForm] CombinedInvoiceModel model)
        {
            var loginFactoryCode = CurrentFactoryCode;
            if (string.IsNullOrEmpty(loginFactoryCode))
                return BadRequest(new { message = "Session expired. Please login again." });

            if (model.InvoiceID <= 0)
                return BadRequest(new { message = "Invoice not specified." });
            if (string.IsNullOrWhiteSpace(model.InvoiceNumber))
                return BadRequest(new { message = "The Invoice Number field is required." });
            if (string.IsNullOrWhiteSpace(model.SCode))
                return BadRequest(new { message = "The Supplier field is required." });
            if (model.InvoiceDate == default)
                return BadRequest(new { message = "The Invoice Date field is required." });

            List<Models.RollData> rolls;
            try
            {
                rolls = JsonSerializer.Deserialize<List<Models.RollData>>(model.RollData ?? "[]") ?? new List<Models.RollData>();
            }
            catch (JsonException)
            {
                return BadRequest(new { message = "Invalid roll data format." });
            }
            if (rolls.Count == 0)
                return BadRequest(new { message = "No roll data found." });

            try
            {
                var invoice = await _context.InvoiceDetails.FirstOrDefaultAsync(i => i.InvoiceID == model.InvoiceID);
                if (invoice == null)
                    return NotFound(new { message = "Invoice not found" });
                if (invoice.FactoryCode != loginFactoryCode)
                    return Forbid();

                var duplicate = await _context.InvoiceDetails.AnyAsync(i =>
                    i.InvoiceID != model.InvoiceID && i.InvoiceNumber == model.InvoiceNumber && i.FactoryCode == loginFactoryCode);
                if (duplicate)
                    return BadRequest(new { message = $"Another invoice with number '{model.InvoiceNumber}' already exists." });

                var itemIds = rolls.Select(r => r.InvoiceItemID).Where(id => id > 0).ToList();
                var items = await _context.InvoiceItemDetails
                    .Where(i => i.InvoiceID == model.InvoiceID && itemIds.Contains(i.InvoiceItemID))
                    .ToListAsync();

                var codes = rolls.Select(r => r.ItemCode).Where(x => !string.IsNullOrEmpty(x)).Distinct().ToList();
                var itemMasters = await _context.ItemMaster.Where(x => codes.Contains(x.ItemCode)).ToListAsync();

                var newSequenceNumbers = new List<string>();
                int nextSeq = 0;
                string factoryPrefix = loginFactoryCode.PadRight(3, '0').Substring(0, 3);

                foreach (var roll in rolls)
                {
                    // ---- NEW roll added while editing: brand-new sequence number ----
                    // (existing rolls are never renumbered because their barcodes are
                    // already printed / pasted on the physical rolls)
                    if (roll.InvoiceItemID <= 0)
                    {
                        var newIm = itemMasters.FirstOrDefault(x => x.ItemCode == roll.ItemCode);
                        if (string.IsNullOrEmpty(roll.ItemCode) || newIm == null)
                            return BadRequest(new { message = $"Item code '{roll.ItemCode}' not found in Item Master." });

                        if (nextSeq == 0)
                        {
                            var lastSequence = await _context.InvoiceItemDetails
                                .Where(i => i.SequenceNumber.StartsWith(factoryPrefix))
                                .OrderByDescending(i => i.SequenceNumber)
                                .Select(i => i.SequenceNumber)
                                .FirstOrDefaultAsync();
                            nextSeq = 1;
                            if (!string.IsNullOrEmpty(lastSequence) &&
                                int.TryParse(lastSequence.Substring(factoryPrefix.Length), out int lastNum))
                                nextSeq = lastNum + 1;
                        }

                        string seq = GenerateFormattedSequence(loginFactoryCode, nextSeq++);
                        _context.InvoiceItemDetails.Add(new InvoiceItem
                        {
                            InvoiceID = model.InvoiceID,
                            ItemID = (int)newIm.ItemID,
                            PONumber = roll.PONumber,
                            Quality = roll.Quality,
                            Colour = roll.Colour,
                            RollNumber = roll.RollNumber ?? "",
                            LotNo = roll.LotNo ?? "",
                            QtyMTS = roll.QtyMTS,
                            CutWidth = roll.CutWidth,
                            GSM = roll.GSM,
                            NetWeightKG = roll.NetWeightKG,
                            SequenceNumber = seq,
                            Status = "Pending",
                            CreatedAt = DateTime.Now,
                            CreatedBy = CurrentUser,
                            ModifiedBy = CurrentUser
                        });
                        newSequenceNumbers.Add(seq);
                        continue;
                    }

                    var item = items.FirstOrDefault(i => i.InvoiceItemID == roll.InvoiceItemID);
                    if (item == null)
                        return BadRequest(new { message = $"Roll {roll.RollNumber} does not belong to this invoice." });

                    if (!string.IsNullOrEmpty(roll.ItemCode))
                    {
                        var im = itemMasters.FirstOrDefault(x => x.ItemCode == roll.ItemCode);
                        if (im == null)
                            return BadRequest(new { message = $"Item code '{roll.ItemCode}' not found in Item Master." });
                        item.ItemID = (int)im.ItemID;
                    }

                    item.RollNumber = roll.RollNumber ?? "";
                    item.LotNo = roll.LotNo ?? "";
                    item.PONumber = roll.PONumber;
                    item.Quality = roll.Quality;
                    item.Colour = roll.Colour;
                    item.QtyMTS = roll.QtyMTS;
                    item.CutWidth = roll.CutWidth;
                    item.GSM = roll.GSM;
                    item.NetWeightKG = roll.NetWeightKG;
                    item.UpdatedAt = DateTime.Now;
                    item.ModifiedBy = CurrentUser;
                }

                // Rolls removed in the grid (only this invoice's own rolls can be deleted)
                int deleted = 0;
                var deleteIds = (model.DeletedItemIds ?? "")
                    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Select(s => int.TryParse(s, out var n) ? n : 0)
                    .Where(n => n > 0 && !itemIds.Contains(n))
                    .Distinct().ToList();
                if (deleteIds.Count > 0)
                {
                    var toDelete = await _context.InvoiceItemDetails
                        .Where(i => i.InvoiceID == model.InvoiceID && deleteIds.Contains(i.InvoiceItemID))
                        .ToListAsync();
                    _context.InvoiceItemDetails.RemoveRange(toDelete);
                    deleted = toDelete.Count;
                }

                invoice.InvoiceNumber = model.InvoiceNumber;
                invoice.SCode = model.SCode;
                invoice.BCode = model.BCode ?? "";
                invoice.InvoiceDate = model.InvoiceDate;
                invoice.IMPNo = model.IMPNo ?? "";
                invoice.CUSDECNo = model.CUSDECNo ?? "";
                invoice.UpdatedAt = DateTime.Now;
                invoice.ModifiedBy = CurrentUser;

                await _context.SaveChangesAsync();
                return Ok(new { success = true, invoiceID = invoice.InvoiceID, updated = items.Count, deleted, added = newSequenceNumbers.Count, sequenceNumbers = newSequenceNumbers });
            }
            catch (Exception ex)
            {
                return BadRequest(new { message = "Error updating invoice", error = ex.Message });
            }
        }

        // Helper: 3-char factory prefix + 7-digit number
        private string GenerateFormattedSequence(string factoryCode, int sequenceNumber)
        {
            string factoryPart = factoryCode.PadRight(3, '0').Substring(0, 3);
            string sequencePart = sequenceNumber.ToString().PadLeft(7, '0');
            return factoryPart + sequencePart;
        }

        // ==============================================
        // POST: Delete invoice (factory checked)
        // ==============================================
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Delete(int id)
        {
            var factoryCode = CurrentFactoryCode;
            if (string.IsNullOrEmpty(factoryCode))
                return BadRequest(new { message = "Session expired. Please login again." });

            try
            {
                var invoice = await _context.InvoiceDetails.FindAsync(id);
                if (invoice == null)
                    return NotFound(new { message = "Invoice not found" });

                if (invoice.FactoryCode != factoryCode)
                    return Forbid();

                var items = _context.InvoiceItemDetails.Where(i => i.InvoiceID == id);
                _context.InvoiceItemDetails.RemoveRange(items);

                _context.InvoiceDetails.Remove(invoice);
                await _context.SaveChangesAsync();

                return Ok(new { message = "Invoice deleted successfully" });
            }
            catch (Exception ex)
            {
                return BadRequest(new { message = "Error deleting invoice", error = ex.Message });
            }
        }

        // ==============================================
        // POST: Delete item (factory checked)
        // ==============================================
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeleteItem(int id)
        {
            var factoryCode = CurrentFactoryCode;
            if (string.IsNullOrEmpty(factoryCode))
                return BadRequest(new { message = "Session expired. Please login again." });

            try
            {
                var item = await _context.InvoiceItemDetails
                    .Include(i => i.Invoice)
                    .FirstOrDefaultAsync(i => i.InvoiceItemID == id);

                if (item == null)
                    return NotFound(new { message = "Item not found" });

                if (item.Invoice == null || item.Invoice.FactoryCode != factoryCode)
                    return Forbid();

                _context.InvoiceItemDetails.Remove(item);
                await _context.SaveChangesAsync();
                return Ok(new { message = "Item deleted successfully" });
            }
            catch (Exception ex)
            {
                return BadRequest(new { message = "Error deleting item", error = ex.Message });
            }
        }
    }
}