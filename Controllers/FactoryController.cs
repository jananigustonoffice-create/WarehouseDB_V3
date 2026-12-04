using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using StoresManagementSystem.Data;
using StoresManagementSystem.Models;
using OfficeOpenXml;
using System.Data;

namespace StoresManagementSystem.Controllers
{
    public class FactoryController : Controller
    {
        private readonly StoresDbContext _context;

        public FactoryController(StoresDbContext context)
        {
            _context = context;
        }

        // =========================================================
        // Logged-in username used for every Save / Edit / Delete
        // =========================================================
        private string CurrentUser =>
            User?.Identity?.IsAuthenticated == true && !string.IsNullOrWhiteSpace(User.Identity.Name)
                ? User.Identity.Name
                : "SYSTEM";

        // Table is managed outside EF migrations (see the same pattern in
        // IssuingController.EnsureAccessorySplitHistoryTable) - Address/Telephone/Email
        // are added to the existing dbo.Factory table on first use if not already present.
        private async Task EnsureFactoryContactColumns()
        {
            await _context.Database.ExecuteSqlRawAsync(@"
                IF COL_LENGTH('dbo.Factory', 'Address') IS NULL
                BEGIN
                    ALTER TABLE dbo.Factory ADD Address NVARCHAR(250) NULL;
                END;

                IF COL_LENGTH('dbo.Factory', 'Telephone') IS NULL
                BEGIN
                    ALTER TABLE dbo.Factory ADD Telephone NVARCHAR(50) NULL;
                END;

                IF COL_LENGTH('dbo.Factory', 'Email') IS NULL
                BEGIN
                    ALTER TABLE dbo.Factory ADD Email NVARCHAR(100) NULL;
                END;");
        }

        // GET: /Factory
        public async Task<IActionResult> Index()
        {
            await EnsureFactoryContactColumns();

            var factories = await _context.Factory
                .Where(f => !f.IsDeleted)
                .ToListAsync();

            return View(factories);
        }

        // GET: /Factory/Get/{factoryCode}
        public async Task<IActionResult> Get(string id)
        {
            await EnsureFactoryContactColumns();

            var factory = await _context.Factory
                .FirstOrDefaultAsync(f => f.FactoryCode == id && !f.IsDeleted);

            if (factory == null)
            {
                return NotFound();
            }
            return Ok(factory);
        }

        // GET: /Factory/GetWarehouses/{factoryCode}
        public async Task<IActionResult> GetWarehouses(string id)
        {
            var warehouses = await _context.WareHouse
                .Where(w => w.FactoryCode == id && !w.IsDeleted)
                .ToListAsync();

            return Ok(warehouses);
        }

        // =========================================================
        // CREATE (SAVE)  -> stores CreatedBy = username
        // =========================================================
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Create(Factory factory)
        {
            await EnsureFactoryContactColumns();

            factory.FactoryCode = (factory.FactoryCode ?? "").Trim().ToUpperInvariant();

            if (string.IsNullOrEmpty(factory.FactoryCode) || factory.FactoryCode.Length > 5 ||
                !System.Text.RegularExpressions.Regex.IsMatch(factory.FactoryCode, "^[A-Z]+$"))
            {
                return BadRequest(new { message = "Factory Code must be letters only (no numbers), max 5 characters." });
            }

            if (!ModelState.IsValid)
                return BadRequest();

            bool codeExists = await _context.Factory
                .AnyAsync(f => f.FactoryCode == factory.FactoryCode && !f.IsDeleted);
            if (codeExists)
                return BadRequest(new { message = "Factory code already exists." });

            var now = DateTime.Now;
            var user = CurrentUser;

            factory.NumberOfSubWarehouses = factory.NumberOfSubWarehouses ?? 0;
            factory.LastUpdated = now;
            factory.CreatedBy = user;
            factory.CreatedOn = now;
            factory.ModifiedBy = user;
            factory.IsDeleted = false;
            factory.DeletedBy = null;
            factory.DeletedOn = null;

            _context.Factory.Add(factory);
            await _context.SaveChangesAsync();

            return Ok(new { savedBy = user, savedOn = now });
        }

        // POST: /Factory/CreateWarehouse
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CreateWarehouse([FromBody] WareHouse warehouse)
        {
            if (!ModelState.IsValid)
                return BadRequest();

            var now = DateTime.Now;
            var user = CurrentUser;

            warehouse.LastUpdated = now;
            warehouse.CreatedBy = user;
            warehouse.CreatedOn = now;
            warehouse.ModifiedBy = user;
            warehouse.IsDeleted = false;

            _context.WareHouse.Add(warehouse);
            await _context.SaveChangesAsync();

            return Ok(new { savedBy = user });
        }

        // =========================================================
        // UPDATE (EDIT)  -> stores ModifiedBy = username
        // CreatedBy is never overwritten.
        // =========================================================
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Update(Factory factory)
        {
            await EnsureFactoryContactColumns();

            if (!ModelState.IsValid)
                return BadRequest();

            var existingFactory = await _context.Factory
                .FirstOrDefaultAsync(f => f.FactoryCode == factory.FactoryCode && !f.IsDeleted);

            if (existingFactory == null)
                return NotFound();

            var now = DateTime.Now;
            var user = CurrentUser;

            existingFactory.FactoryName = factory.FactoryName;
            existingFactory.Address = factory.Address;
            existingFactory.Telephone = factory.Telephone;
            existingFactory.Email = factory.Email;
            existingFactory.NumberOfSubWarehouses = factory.NumberOfSubWarehouses ?? 0;
            existingFactory.LastUpdated = now;
            existingFactory.ModifiedBy = user;   // <-- who edited

            _context.Factory.Update(existingFactory);
            await _context.SaveChangesAsync();

            return Ok(new { modifiedBy = user, modifiedOn = now });
        }

        // =========================================================
        // DELETE (SOFT)  -> stores DeletedBy = username
        // Row is kept, IsDeleted = 1, so the username survives.
        // =========================================================
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Delete(string id)
        {
            var factory = await _context.Factory
                .FirstOrDefaultAsync(f => f.FactoryCode == id && !f.IsDeleted);

            if (factory == null)
                return NotFound();

            var now = DateTime.Now;
            var user = CurrentUser;

            factory.IsDeleted = true;
            factory.DeletedBy = user;
            factory.DeletedOn = now;
            factory.ModifiedBy = user;
            factory.LastUpdated = now;
            _context.Factory.Update(factory);

            // Soft-delete the child warehouses too
            var warehouses = await _context.WareHouse
                .Where(w => w.FactoryCode == id && !w.IsDeleted)
                .ToListAsync();

            foreach (var w in warehouses)
            {
                w.IsDeleted = true;
                w.DeletedBy = user;
                w.DeletedOn = now;
                w.ModifiedBy = user;
                w.LastUpdated = now;
                _context.WareHouse.Update(w);
            }

            await _context.SaveChangesAsync();

            return Ok(new { deletedBy = user, deletedOn = now });
        }

        // =========================================================
        // BULK CREATE WAREHOUSES
        // =========================================================
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CreateWarehouses([FromBody] List<WareHouse> warehouses)
        {
            if (!ModelState.IsValid || warehouses == null || !warehouses.Any())
                return BadRequest();

            var now = DateTime.Now;
            var user = CurrentUser;
            var factoryCode = warehouses.First().FactoryCode;

            foreach (var warehouse in warehouses)
            {
                warehouse.LastUpdated = now;
                warehouse.CreatedBy = user;
                warehouse.CreatedOn = now;
                warehouse.ModifiedBy = user;
                warehouse.IsDeleted = false;
                _context.WareHouse.Add(warehouse);
            }

            await _context.SaveChangesAsync();

            // Recalculate the factory's warehouse count from the database
            var factory = await _context.Factory
                .FirstOrDefaultAsync(f => f.FactoryCode == factoryCode && !f.IsDeleted);

            if (factory != null)
            {
                factory.NumberOfSubWarehouses = await _context.WareHouse
                    .CountAsync(w => w.FactoryCode == factoryCode && !w.IsDeleted);

                factory.LastUpdated = now;
                factory.ModifiedBy = user;
                _context.Factory.Update(factory);
                await _context.SaveChangesAsync();
            }

            return Ok(new { savedBy = user });
        }

        // =========================================================
        // DELETE A SINGLE WAREHOUSE (SOFT)
        // =========================================================
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> DeleteWarehouse(string id)
        {
            var warehouse = await _context.WareHouse
                .FirstOrDefaultAsync(w => w.WareHouseCode == id && !w.IsDeleted);

            if (warehouse == null)
                return NotFound();

            var now = DateTime.Now;
            var user = CurrentUser;
            var factoryCode = warehouse.FactoryCode;

            warehouse.IsDeleted = true;
            warehouse.DeletedBy = user;
            warehouse.DeletedOn = now;
            warehouse.ModifiedBy = user;
            warehouse.LastUpdated = now;

            _context.WareHouse.Update(warehouse);
            await _context.SaveChangesAsync();

            // Refresh the factory's warehouse count
            var factory = await _context.Factory
                .FirstOrDefaultAsync(f => f.FactoryCode == factoryCode && !f.IsDeleted);

            if (factory != null)
            {
                factory.NumberOfSubWarehouses = await _context.WareHouse
                    .CountAsync(w => w.FactoryCode == factoryCode && !w.IsDeleted);

                factory.LastUpdated = now;
                factory.ModifiedBy = user;

                _context.Factory.Update(factory);
                await _context.SaveChangesAsync();
            }

            return Ok(new { deletedBy = user, deletedOn = now });
        }

        // =========================================================
        // BULK UPDATE WAREHOUSES
        // =========================================================
        [HttpPut]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> UpdateWarehouses([FromBody] List<WareHouse> warehouses)
        {
            if (!ModelState.IsValid || warehouses == null || !warehouses.Any())
                return BadRequest();

            var now = DateTime.Now;
            var user = CurrentUser;
            var factoryCode = warehouses.First().FactoryCode;

            foreach (var warehouse in warehouses)
            {
                var existingWarehouse = await _context.WareHouse
                    .FirstOrDefaultAsync(w => w.WareHouseCode == warehouse.WareHouseCode);

                if (existingWarehouse != null)
                {
                    // EDIT -> ModifiedBy
                    existingWarehouse.WareHouseName = warehouse.WareHouseName;
                    existingWarehouse.LastUpdated = now;
                    existingWarehouse.ModifiedBy = user;
                    existingWarehouse.IsDeleted = false;   // re-activate if it had been soft-deleted
                    _context.WareHouse.Update(existingWarehouse);
                }
                else
                {
                    // NEW -> CreatedBy
                    warehouse.LastUpdated = now;
                    warehouse.CreatedBy = user;
                    warehouse.CreatedOn = now;
                    warehouse.ModifiedBy = user;
                    warehouse.IsDeleted = false;
                    _context.WareHouse.Add(warehouse);
                }
            }

            await _context.SaveChangesAsync();

            var factory = await _context.Factory
                .FirstOrDefaultAsync(f => f.FactoryCode == factoryCode && !f.IsDeleted);

            if (factory != null)
            {
                factory.NumberOfSubWarehouses = await _context.WareHouse
                    .CountAsync(w => w.FactoryCode == factoryCode && !w.IsDeleted);

                factory.LastUpdated = now;
                factory.ModifiedBy = user;
                _context.Factory.Update(factory);
                await _context.SaveChangesAsync();
            }

            return Ok(new { modifiedBy = user });
        }

        // =========================================================
        // Export to Excel - respects the current search filter
        // =========================================================
        [HttpGet]
        public async Task<IActionResult> ExportToExcel(string search = "")
        {
            await EnsureFactoryContactColumns();

            var query = _context.Factory.Where(f => !f.IsDeleted).AsNoTracking();

            if (!string.IsNullOrWhiteSpace(search))
            {
                search = search.Trim();
                query = query.Where(f => f.FactoryCode.Contains(search) || f.FactoryName.Contains(search));
            }

            var factories = await query.OrderBy(f => f.FactoryName).ToListAsync();

            ExcelPackage.LicenseContext = LicenseContext.NonCommercial;

            using (var package = new ExcelPackage())
            {
                var worksheet = package.Workbook.Worksheets.Add("Factories");

                worksheet.Cells[1, 1].Value = $"Factory List - Generated on {DateTime.Now:dd-MM-yyyy HH:mm}";
                worksheet.Cells[1, 1, 1, 8].Merge = true;
                worksheet.Cells[1, 1].Style.Font.Bold = true;
                worksheet.Cells[1, 1].Style.Font.Size = 14;
                worksheet.Cells[1, 1].Style.HorizontalAlignment = OfficeOpenXml.Style.ExcelHorizontalAlignment.Center;

                worksheet.Cells[2, 1].Value = "Factory Code";
                worksheet.Cells[2, 2].Value = "Factory Name";
                worksheet.Cells[2, 3].Value = "Address";
                worksheet.Cells[2, 4].Value = "Telephone";
                worksheet.Cells[2, 5].Value = "Email";
                worksheet.Cells[2, 6].Value = "Sub-Warehouses";
                worksheet.Cells[2, 7].Value = "Saved By";
                worksheet.Cells[2, 8].Value = "Edited By";

                using (var range = worksheet.Cells[2, 1, 2, 8])
                {
                    range.Style.Font.Bold = true;
                    range.Style.Fill.PatternType = OfficeOpenXml.Style.ExcelFillStyle.Solid;
                    range.Style.Fill.BackgroundColor.SetColor(System.Drawing.Color.LightGray);
                }

                int row = 3;
                foreach (var f in factories)
                {
                    worksheet.Cells[row, 1].Value = f.FactoryCode;
                    worksheet.Cells[row, 2].Value = f.FactoryName;
                    worksheet.Cells[row, 3].Value = f.Address ?? "-";
                    worksheet.Cells[row, 4].Value = f.Telephone ?? "-";
                    worksheet.Cells[row, 5].Value = f.Email ?? "-";
                    worksheet.Cells[row, 6].Value = f.NumberOfSubWarehouses ?? 0;
                    worksheet.Cells[row, 7].Value = f.CreatedBy ?? "-";
                    worksheet.Cells[row, 8].Value = f.ModifiedBy ?? "-";
                    row++;
                }

                worksheet.Cells[1, 1, row - 1, 8].AutoFitColumns();

                var stream = new MemoryStream();
                package.SaveAs(stream);
                stream.Position = 0;
                string fileName = $"Factories_{DateTime.Now:yyyyMMdd_HHmmss}.xlsx";
                return File(stream, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fileName);
            }
        }
    }
}