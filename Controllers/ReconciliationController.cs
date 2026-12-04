using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using OfficeOpenXml;
using StoresManagementSystem.Data;
using System;
using System.Collections.Generic;
using System.Data;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace StoresManagementSystem.Controllers
{
    [Authorize]
    public class ReconciliationController : Controller
    {
        private readonly StoresDbContext _context;
        private readonly ILogger<ReconciliationController> _logger;

        public ReconciliationController(StoresDbContext context, ILogger<ReconciliationController> logger)
        {
            _context = context;
            _logger = logger;
        }

        public async Task<IActionResult> Index()
        {
            await EnsureSchemaAsync();
            return View();
        }

        public async Task<IActionResult> AddReconciliation()
        {
            await EnsureSchemaAsync();
            return View();
        }

        // ================================================================
        // Schema (created on first use - this project has no migrations,
        // new tables are provisioned the same way Requisition/Accessories
        // do it: an idempotent IF OBJECT_ID(...) IS NULL CREATE TABLE).
        // ================================================================
        private async Task EnsureSchemaAsync()
        {
            const string sql = @"
IF OBJECT_ID('dbo.FabricBOMItems', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.FabricBOMItems (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        Style NVARCHAR(50) NOT NULL,
        ItemCode NVARCHAR(50) NOT NULL,
        ItemName NVARCHAR(200) NULL,
        UOM NVARCHAR(50) NULL,
        RequiredQty DECIMAL(18,2) NOT NULL DEFAULT 0,
        SourceFile NVARCHAR(255) NULL,
        CreatedBy NVARCHAR(100) NULL,
        CreatedDate DATETIME2 NOT NULL DEFAULT GETDATE(),
        ModifiedBy NVARCHAR(100) NULL,
        ModifiedDate DATETIME2 NULL,
        CONSTRAINT UQ_FabricBOMItems_StyleItem UNIQUE (Style, ItemCode)
    );
END;

IF OBJECT_ID('dbo.FabricReconciliations', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.FabricReconciliations (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        Style NVARCHAR(50) NOT NULL,
        Remarks NVARCHAR(500) NULL,
        CreatedBy NVARCHAR(100) NULL,
        CreatedDate DATETIME2 NOT NULL DEFAULT GETDATE()
    );
END;

IF OBJECT_ID('dbo.FabricReconciliationDetails', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.FabricReconciliationDetails (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        ReconciliationId INT NOT NULL,
        ItemCode NVARCHAR(50) NOT NULL,
        ItemName NVARCHAR(200) NULL,
        UOM NVARCHAR(50) NULL,
        RequiredQty DECIMAL(18,2) NOT NULL DEFAULT 0,
        IssuedQty DECIMAL(18,2) NOT NULL DEFAULT 0,
        VarianceQty DECIMAL(18,2) NOT NULL DEFAULT 0,
        CONSTRAINT FK_FabricReconciliationDetails_Header FOREIGN KEY (ReconciliationId)
            REFERENCES dbo.FabricReconciliations(Id) ON DELETE CASCADE
    );
END;

IF OBJECT_ID('dbo.GarmentBomItems', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.GarmentBomItems (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        CustomerCode NVARCHAR(50) NOT NULL,
        CustomerName NVARCHAR(100) NULL,
        Style NVARCHAR(50) NOT NULL,
        TechPackNo NVARCHAR(50) NULL,
        Section NVARCHAR(100) NULL,
        ItemNo NVARCHAR(50) NULL,
        DevNo NVARCHAR(50) NULL,
        Description NVARCHAR(500) NULL,
        Composition NVARCHAR(500) NULL,
        Placement NVARCHAR(500) NULL,
        Qty DECIMAL(18,4) NOT NULL DEFAULT 0,
        UOM NVARCHAR(20) NULL,
        Colorway NVARCHAR(200) NULL,
        ColorCode NVARCHAR(200) NULL,
        Quality NVARCHAR(50) NULL,
        RowNo INT NOT NULL,
        SourceFile NVARCHAR(255) NULL,
        CreatedBy NVARCHAR(100) NULL,
        CreatedDate DATETIME2 NOT NULL DEFAULT GETDATE()
    );
    CREATE INDEX IX_GarmentBomItems_Style ON dbo.GarmentBomItems (Style);
    CREATE INDEX IX_GarmentBomItems_CustomerCode ON dbo.GarmentBomItems (CustomerCode);
END;

IF OBJECT_ID('dbo.GarmentBomItems', 'U') IS NOT NULL AND COL_LENGTH('dbo.GarmentBomItems', 'CustomerCode') IS NULL
BEGIN
    ALTER TABLE dbo.GarmentBomItems ADD CustomerCode NVARCHAR(50) NOT NULL CONSTRAINT DF_GarmentBomItems_CustomerCode DEFAULT ('');
    ALTER TABLE dbo.GarmentBomItems DROP CONSTRAINT DF_GarmentBomItems_CustomerCode;
    CREATE INDEX IX_GarmentBomItems_CustomerCode ON dbo.GarmentBomItems (CustomerCode);
END;

IF OBJECT_ID('dbo.GarmentBomItems', 'U') IS NOT NULL AND COL_LENGTH('dbo.GarmentBomItems', 'CustomerName') IS NULL
BEGIN
    ALTER TABLE dbo.GarmentBomItems ADD CustomerName NVARCHAR(100) NULL;
END;

IF OBJECT_ID('dbo.GarmentBomItems', 'U') IS NOT NULL AND COL_LENGTH('dbo.GarmentBomItems', 'Quality') IS NULL
BEGIN
    ALTER TABLE dbo.GarmentBomItems ADD Quality NVARCHAR(50) NULL;
END;";

            await _context.Database.ExecuteSqlRawAsync(sql);
        }

        // ================================================================
        // Customers (Buyers) - for the mandatory dropdown on Tech Pack BOM upload
        // ================================================================
        [HttpGet]
        public async Task<IActionResult> GetCustomers()
        {
            var customers = await _context.Buyer
                .Where(b => !b.IsDeleted)
                .OrderBy(b => b.BName)
                .Select(b => new { code = b.BCode, name = b.BName })
                .ToListAsync();

            return Json(new { success = true, data = customers });
        }

        // ================================================================
        // Upload BOM  (Style, Item Code, Item Name, UOM, Required Qty)
        // ================================================================
        [HttpPost]
        public async Task<IActionResult> UploadBOM(IFormFile excelFile)
        {
            if (excelFile == null || excelFile.Length == 0)
                return Json(new { success = false, message = "Please select a file to upload." });

            var ext = Path.GetExtension(excelFile.FileName).ToLowerInvariant();
            if (ext != ".xlsx" && ext != ".xls")
                return Json(new { success = false, message = "Please upload an Excel file (.xlsx or .xls)." });

            await EnsureSchemaAsync();

            try
            {
                ExcelPackage.LicenseContext = LicenseContext.NonCommercial;

                var rows = new List<(string Style, string ItemCode, string ItemName, string UOM, decimal RequiredQty)>();

                using (var stream = new MemoryStream())
                {
                    await excelFile.CopyToAsync(stream);
                    using var package = new ExcelPackage(stream);
                    var sheet = package.Workbook.Worksheets.FirstOrDefault(s => s.Dimension != null);
                    if (sheet == null)
                        return Json(new { success = false, message = "The uploaded file has no data." });

                    var columnMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                    for (int col = 1; col <= sheet.Dimension.End.Column; col++)
                    {
                        var header = sheet.Cells[1, col].Text?.Trim();
                        if (!string.IsNullOrEmpty(header)) columnMap[header] = col;
                    }

                    if (!columnMap.ContainsKey("Style") || !columnMap.ContainsKey("Item Code") || !columnMap.ContainsKey("Required Qty"))
                    {
                        return Json(new
                        {
                            success = false,
                            message = "Excel must contain at least the columns: Style, Item Code, Required Qty (Item Name and UOM are optional)."
                        });
                    }

                    for (int row = 2; row <= sheet.Dimension.End.Row; row++)
                    {
                        var style = sheet.Cells[row, columnMap["Style"]].Text?.Trim();
                        var itemCode = sheet.Cells[row, columnMap["Item Code"]].Text?.Trim();
                        if (string.IsNullOrWhiteSpace(style) || string.IsNullOrWhiteSpace(itemCode)) continue;

                        var itemName = columnMap.ContainsKey("Item Name") ? sheet.Cells[row, columnMap["Item Name"]].Text?.Trim() : null;
                        var uom = columnMap.ContainsKey("UOM") ? sheet.Cells[row, columnMap["UOM"]].Text?.Trim() : null;
                        var qtyText = sheet.Cells[row, columnMap["Required Qty"]].Text?.Trim();

                        if (!decimal.TryParse(qtyText, out var requiredQty))
                        {
                            _logger.LogWarning("BOM row {Row} has an invalid Required Qty: {QtyText}", row, qtyText);
                            continue;
                        }

                        rows.Add((style, itemCode, itemName, uom, requiredQty));
                    }
                }

                if (rows.Count == 0)
                    return Json(new { success = false, message = "No valid BOM rows found in the Excel file." });

                // Fill in missing Item Name / UOM from ItemMaster where possible.
                var itemCodes = rows.Select(r => r.ItemCode).Distinct().ToList();
                var itemLookup = await _context.ItemMaster
                    .Where(i => itemCodes.Contains(i.ItemCode))
                    .Select(i => new { i.ItemCode, i.ItemName, i.UOM })
                    .ToDictionaryAsync(i => i.ItemCode, i => (i.ItemName, i.UOM));

                var currentUser = User.Identity?.Name ?? "System";
                int inserted = 0, updated = 0;

                var conn = _context.Database.GetDbConnection();
                await conn.OpenAsync();
                try
                {
                    foreach (var r in rows)
                    {
                        var itemName = r.ItemName;
                        var uom = r.UOM;
                        if (string.IsNullOrWhiteSpace(itemName) && itemLookup.TryGetValue(r.ItemCode, out var found))
                            itemName = found.ItemName;
                        if (string.IsNullOrWhiteSpace(uom) && itemLookup.TryGetValue(r.ItemCode, out var found2))
                            uom = found2.UOM;

                        using var cmd = conn.CreateCommand();
                        cmd.CommandText = @"
IF EXISTS (SELECT 1 FROM dbo.FabricBOMItems WHERE Style = @Style AND ItemCode = @ItemCode)
    UPDATE dbo.FabricBOMItems
       SET RequiredQty = @RequiredQty, ItemName = @ItemName, UOM = @UOM,
           ModifiedBy = @User, ModifiedDate = GETDATE()
     WHERE Style = @Style AND ItemCode = @ItemCode;
ELSE
    INSERT INTO dbo.FabricBOMItems (Style, ItemCode, ItemName, UOM, RequiredQty, SourceFile, CreatedBy, CreatedDate)
    VALUES (@Style, @ItemCode, @ItemName, @UOM, @RequiredQty, @SourceFile, @User, GETDATE());";

                        AddParam(cmd, "@Style", r.Style);
                        AddParam(cmd, "@ItemCode", r.ItemCode);
                        AddParam(cmd, "@ItemName", (object)itemName ?? DBNull.Value);
                        AddParam(cmd, "@UOM", (object)uom ?? DBNull.Value);
                        AddParam(cmd, "@RequiredQty", r.RequiredQty);
                        AddParam(cmd, "@SourceFile", excelFile.FileName);
                        AddParam(cmd, "@User", currentUser);

                        // A single MERGE-style statement can't easily report which branch ran,
                        // so just track total processed and let the existence check above decide.
                        bool existedBefore;
                        using (var checkCmd = conn.CreateCommand())
                        {
                            checkCmd.CommandText = "SELECT COUNT(*) FROM dbo.FabricBOMItems WHERE Style = @Style AND ItemCode = @ItemCode;";
                            AddParam(checkCmd, "@Style", r.Style);
                            AddParam(checkCmd, "@ItemCode", r.ItemCode);
                            existedBefore = Convert.ToInt32(await checkCmd.ExecuteScalarAsync()) > 0;
                        }

                        await cmd.ExecuteNonQueryAsync();
                        if (existedBefore) updated++; else inserted++;
                    }
                }
                finally
                {
                    await conn.CloseAsync();
                }

                return Json(new
                {
                    success = true,
                    message = $"BOM upload complete: {inserted} item(s) added, {updated} item(s) updated across {rows.Select(r => r.Style).Distinct().Count()} style(s)."
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error processing Fabric BOM Excel file");
                return Json(new { success = false, message = "Error processing file: " + ex.Message });
            }
        }

        // ================================================================
        // Inspect a BOM file before upload, so the Style / Tech Pack No
        // fields can be pre-filled from the sheet's own content instead of
        // guessed from the filename (filenames aren't consistently
        // "Style_TechPack_BOM" - e.g. 1534_1310_BOM.xlsx has the Quality
        // code, not the tech pack no, as the 2nd segment).
        // ================================================================
        [HttpPost]
        public async Task<IActionResult> InspectBOM(IFormFile excelFile)
        {
            if (excelFile == null || excelFile.Length == 0)
                return Json(new { success = false });

            try
            {
                ExcelPackage.LicenseContext = LicenseContext.NonCommercial;

                using var stream = new MemoryStream();
                await excelFile.CopyToAsync(stream);
                using var package = new ExcelPackage(stream);
                var sheet = package.Workbook.Worksheets.FirstOrDefault(s => s.Dimension != null);
                if (sheet == null || !TryFindHeaderRow(sheet, out int headerRow, out int sectionCol))
                    return Json(new { success = false });

                var style = FindMetadataLabelValue(sheet, headerRow, "Style No", "Style Number", "Style")
                    ?? FindMetadataFromCombinedText(sheet, headerRow, @"Style\s*No\.?\s+(\S+)");

                var techPackNo = FindMetadataLabelValue(sheet, headerRow, "TP Number", "Tech Pack No", "TechPackNo", "TeckPackNo", "Tech Pack Number")
                    ?? FindMetadataFromCombinedText(sheet, headerRow, @"\bTP\s*[:#]?\s*(\d{3,})\b", "TP");

                if (string.IsNullOrEmpty(techPackNo))
                {
                    var map = MapColumns(sheet, headerRow, sectionCol);
                    if (map.TechPackNoCol > 0 && map.NoCol > 0)
                    {
                        for (int r = headerRow + 1; r <= sheet.Dimension.End.Row; r++)
                        {
                            if (string.IsNullOrWhiteSpace(sheet.Cells[r, map.NoCol].Text)) continue; // divider row
                            var val = sheet.Cells[r, map.TechPackNoCol].Text?.Trim();
                            if (!string.IsNullOrEmpty(val)) { techPackNo = val; break; }
                        }
                    }
                }

                return Json(new { success = true, style, techPackNo });
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not inspect BOM file before upload");
                return Json(new { success = false });
            }
        }

        // ================================================================
        // Upload full Garment BOM (Section / No / Dev No / Description /
        // Composition / Placement / Qty + one column per colorway), as
        // exported from the tech pack - e.g. 2644_TP28958_BOM.xlsx.
        // Normalized: one row inserted per BOM line per colorway.
        // ================================================================
        [HttpPost]
        public async Task<IActionResult> UploadFullBOM(IFormFile excelFile, string customerCode, string style, string techPackNo)
        {
            if (excelFile == null || excelFile.Length == 0)
                return Json(new { success = false, message = "Please select a file to upload." });

            var ext = Path.GetExtension(excelFile.FileName).ToLowerInvariant();
            if (ext != ".xlsx" && ext != ".xls")
                return Json(new { success = false, message = "Please upload an Excel file (.xlsx or .xls)." });

            if (string.IsNullOrWhiteSpace(customerCode))
                return Json(new { success = false, message = "Customer is required." });

            if (string.IsNullOrWhiteSpace(style))
                return Json(new { success = false, message = "Style is required." });

            await EnsureSchemaAsync();

            var customer = await _context.Buyer.FirstOrDefaultAsync(b => b.BCode == customerCode && !b.IsDeleted);
            if (customer == null)
                return Json(new { success = false, message = "Selected customer was not found." });

            var styleTrimmed = style.Trim();
            var techPackTrimmed = string.IsNullOrWhiteSpace(techPackNo) ? null : techPackNo.Trim();

            if (await IsDuplicateBomUploadAsync(customerCode, styleTrimmed, techPackTrimmed, excelFile.FileName))
            {
                return Json(new
                {
                    success = false,
                    message = $"This BOM has already been uploaded for {customer.BName} - style {styleTrimmed}" +
                        (techPackTrimmed != null ? $" (Tech Pack {techPackTrimmed})" : "") +
                        ". Re-uploading the same BOM is not allowed."
                });
            }

            try
            {
                ExcelPackage.LicenseContext = LicenseContext.NonCommercial;

                var rows = new List<(string Section, string ItemNo, string DevNo, string Description,
                    string Composition, string Placement, decimal Qty, string UOM, string Colorway, string ColorCode, string Quality, int RowNo)>();

                using (var stream = new MemoryStream())
                {
                    await excelFile.CopyToAsync(stream);
                    using var package = new ExcelPackage(stream);
                    var sheet = package.Workbook.Worksheets.FirstOrDefault(s => s.Dimension != null);
                    if (sheet == null)
                        return Json(new { success = false, message = "The uploaded file has no data." });

                    if (!TryFindHeaderRow(sheet, out int headerRow, out int sectionCol))
                        return Json(new { success = false, message = "Could not find the 'Section' header row in the BOM file." });

                    var map = MapColumns(sheet, headerRow, sectionCol);
                    if (map.NoCol < 0 || map.QtyCol < 0)
                        return Json(new { success = false, message = "The BOM file must contain 'No' and 'Qty' columns." });

                    int rowNo = 0;
                    for (int r = headerRow + 1; r <= sheet.Dimension.End.Row; r++)
                    {
                        var itemNo = sheet.Cells[r, map.NoCol].Text?.Trim();
                        if (string.IsNullOrWhiteSpace(itemNo)) continue; // section divider / footer row

                        rowNo++;
                        var section = sheet.Cells[r, sectionCol].Text?.Trim();
                        var devNo = map.DevNoCol > 0 ? sheet.Cells[r, map.DevNoCol].Text?.Trim() : null;
                        var description = map.DescCol > 0 ? sheet.Cells[r, map.DescCol].Text?.Trim() : null;
                        var composition = map.CompCol > 0 ? sheet.Cells[r, map.CompCol].Text?.Trim() : null;
                        var placement = map.PlacementCol > 0 ? sheet.Cells[r, map.PlacementCol].Text?.Trim() : null;
                        var quality = map.QualityCol > 0 ? sheet.Cells[r, map.QualityCol].Text?.Trim() : null;
                        var qtyText = sheet.Cells[r, map.QtyCol].Text?.Trim() ?? "";

                        var qtyMatch = Regex.Match(qtyText, @"^([\d,]+\.?\d*)\s*(.*)$");
                        decimal qty = 0;
                        string uom = qtyText;
                        if (qtyMatch.Success && decimal.TryParse(qtyMatch.Groups[1].Value.Replace(",", ""), out var parsedQty))
                        {
                            qty = parsedQty;
                            uom = qtyMatch.Groups[2].Value.Trim();
                        }

                        foreach (var (col, colorwayName) in map.ColorwayCols)
                        {
                            var colorCode = sheet.Cells[r, col].Text?.Trim();
                            rows.Add((section, itemNo, devNo, description, composition, placement, qty, uom, colorwayName, colorCode, quality, rowNo));
                        }
                    }
                }

                if (rows.Count == 0)
                    return Json(new { success = false, message = "No valid BOM rows found in the Excel file." });

                var currentUser = User.Identity?.Name ?? "System";
                var conn = _context.Database.GetDbConnection();
                await conn.OpenAsync();
                try
                {
                    foreach (var r in rows)
                    {
                        using var cmd = conn.CreateCommand();
                        cmd.CommandText = @"
INSERT INTO dbo.GarmentBomItems
    (CustomerCode, CustomerName, Style, TechPackNo, Section, ItemNo, DevNo, Description, Composition, Placement, Qty, UOM, Colorway, ColorCode, Quality, RowNo, SourceFile, CreatedBy, CreatedDate)
VALUES
    (@CustomerCode, @CustomerName, @Style, @TechPackNo, @Section, @ItemNo, @DevNo, @Description, @Composition, @Placement, @Qty, @UOM, @Colorway, @ColorCode, @Quality, @RowNo, @SourceFile, @User, GETDATE());";
                        AddParam(cmd, "@CustomerCode", customer.BCode);
                        AddParam(cmd, "@CustomerName", (object)customer.BName ?? DBNull.Value);
                        AddParam(cmd, "@Style", styleTrimmed);
                        AddParam(cmd, "@TechPackNo", (object)techPackTrimmed ?? DBNull.Value);
                        AddParam(cmd, "@Section", (object)r.Section ?? DBNull.Value);
                        AddParam(cmd, "@ItemNo", r.ItemNo);
                        AddParam(cmd, "@DevNo", (object)r.DevNo ?? DBNull.Value);
                        AddParam(cmd, "@Description", (object)r.Description ?? DBNull.Value);
                        AddParam(cmd, "@Composition", (object)r.Composition ?? DBNull.Value);
                        AddParam(cmd, "@Placement", (object)r.Placement ?? DBNull.Value);
                        AddParam(cmd, "@Qty", r.Qty);
                        AddParam(cmd, "@UOM", (object)r.UOM ?? DBNull.Value);
                        AddParam(cmd, "@Colorway", (object)r.Colorway ?? DBNull.Value);
                        AddParam(cmd, "@ColorCode", (object)r.ColorCode ?? DBNull.Value);
                        AddParam(cmd, "@Quality", (object)r.Quality ?? DBNull.Value);
                        AddParam(cmd, "@RowNo", r.RowNo);
                        AddParam(cmd, "@SourceFile", excelFile.FileName);
                        AddParam(cmd, "@User", currentUser);
                        await cmd.ExecuteNonQueryAsync();
                    }
                }
                finally
                {
                    await conn.CloseAsync();
                }

                var lineCount = rows.Select(r => r.RowNo).Distinct().Count();
                return Json(new
                {
                    success = true,
                    message = $"Garment BOM upload complete: {rows.Count} record(s) inserted ({lineCount} BOM line(s) x {colorwayCountText(rows)} colorway(s)) for {customer.BName} - style {style}."
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error processing Garment BOM Excel file");
                return Json(new { success = false, message = "Error processing file: " + ex.Message });
            }

            static string colorwayCountText(List<(string Section, string ItemNo, string DevNo, string Description,
                string Composition, string Placement, decimal Qty, string UOM, string Colorway, string ColorCode, string Quality, int RowNo)> rows)
            {
                var firstLine = rows.Select(r => r.RowNo).First();
                return rows.Count(r => r.RowNo == firstLine).ToString();
            }
        }

        private async Task<bool> IsDuplicateBomUploadAsync(string customerCode, string style, string techPackNo, string sourceFile)
        {
            var conn = _context.Database.GetDbConnection();
            await conn.OpenAsync();
            try
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"
SELECT COUNT(*) FROM dbo.GarmentBomItems
WHERE CustomerCode = @CustomerCode
  AND Style = @Style
  AND (ISNULL(TechPackNo, '') = ISNULL(@TechPackNo, '') OR SourceFile = @SourceFile);";
                AddParam(cmd, "@CustomerCode", customerCode);
                AddParam(cmd, "@Style", style);
                AddParam(cmd, "@TechPackNo", (object)techPackNo ?? DBNull.Value);
                AddParam(cmd, "@SourceFile", sourceFile);
                var count = Convert.ToInt32(await cmd.ExecuteScalarAsync());
                return count > 0;
            }
            finally
            {
                await conn.CloseAsync();
            }
        }

        private class BomColumnMap
        {
            public int NoCol;
            public int DevNoCol;
            public int DescCol;
            public int CompCol;
            public int PlacementCol;
            public int QtyCol;
            public int QualityCol;
            public int TechPackNoCol;
            public List<(int Col, string Name)> ColorwayCols = new();
        }

        // The BOM export has title/note rows above the real header, so locate
        // the header row by finding the "Section" cell instead of assuming row 1.
        private static bool TryFindHeaderRow(ExcelWorksheet sheet, out int headerRow, out int sectionCol)
        {
            headerRow = -1;
            sectionCol = -1;
            for (int r = 1; r <= sheet.Dimension.End.Row; r++)
            {
                for (int c = 1; c <= sheet.Dimension.End.Column; c++)
                {
                    if (string.Equals(sheet.Cells[r, c].Text?.Trim(), "Section", StringComparison.OrdinalIgnoreCase))
                    {
                        headerRow = r;
                        sectionCol = c;
                        return true;
                    }
                }
            }
            return false;
        }

        private static BomColumnMap MapColumns(ExcelWorksheet sheet, int headerRow, int sectionCol)
        {
            var map = new BomColumnMap();
            for (int c = sectionCol; c <= sheet.Dimension.End.Column; c++)
            {
                var header = sheet.Cells[headerRow, c].Text?.Trim();
                if (string.IsNullOrEmpty(header)) continue;

                var normalized = header.Replace(" ", "");

                if (string.Equals(header, "No", StringComparison.OrdinalIgnoreCase)) map.NoCol = c;
                else if (string.Equals(header, "Dev No", StringComparison.OrdinalIgnoreCase)) map.DevNoCol = c;
                else if (string.Equals(header, "Description", StringComparison.OrdinalIgnoreCase)) map.DescCol = c;
                else if (string.Equals(header, "Composition", StringComparison.OrdinalIgnoreCase)) map.CompCol = c;
                else if (header.IndexOf("Placement", StringComparison.OrdinalIgnoreCase) >= 0) map.PlacementCol = c;
                else if (string.Equals(header, "Qty", StringComparison.OrdinalIgnoreCase)) map.QtyCol = c;
                else if (string.Equals(header, "Quality", StringComparison.OrdinalIgnoreCase)) map.QualityCol = c;
                // "TeckPackNo"/"TechPackNo" (typo variants) - captured separately, never as a colorway.
                else if (string.Equals(normalized, "TeckPackNo", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(normalized, "TechPackNo", StringComparison.OrdinalIgnoreCase)) map.TechPackNoCol = c;
                else if (map.QtyCol > 0 && c > map.QtyCol) map.ColorwayCols.Add((c, header));
            }
            return map;
        }

        // Scans the metadata rows above the header row for a "Label" (column 1) / "Value" (column 2)
        // pair, e.g. "Style No" | "1534" or "TP Number" | "TP34000".
        private static string FindMetadataLabelValue(ExcelWorksheet sheet, int headerRow, params string[] labelNames)
        {
            for (int r = 1; r < headerRow; r++)
            {
                var label = sheet.Cells[r, 1].Text?.Trim();
                if (string.IsNullOrEmpty(label)) continue;

                foreach (var name in labelNames)
                {
                    if (string.Equals(label, name, StringComparison.OrdinalIgnoreCase))
                    {
                        var value = sheet.Cells[r, 2].Text?.Trim();
                        if (!string.IsNullOrEmpty(value)) return value;
                    }
                }
            }
            return null;
        }

        // Fallback for BOM exports that combine everything into one title string per cell,
        // e.g. "Style No 2644 | A-01703 Industry Bib Trouser stretch | BOM: 2644 - 1832 | TP 28958".
        private static string FindMetadataFromCombinedText(ExcelWorksheet sheet, int headerRow, string pattern, string prefix = "")
        {
            for (int r = 1; r < headerRow; r++)
            {
                for (int c = 1; c <= sheet.Dimension.End.Column; c++)
                {
                    var text = sheet.Cells[r, c].Text;
                    if (string.IsNullOrEmpty(text)) continue;

                    var m = Regex.Match(text, pattern, RegexOptions.IgnoreCase);
                    if (m.Success) return prefix + m.Groups[1].Value.Trim();
                }
            }
            return null;
        }

        // ================================================================
        // View BOM Details tab - cascading filters (Buyer -> Style ->
        // Quality -> Colour -> Tech Pack No) purely over GarmentBomItems.
        // ================================================================
        [HttpGet]
        public async Task<IActionResult> GetGarmentBomBuyers()
        {
            await EnsureSchemaAsync();

            var list = new List<object>();
            var conn = _context.Database.GetDbConnection();
            await conn.OpenAsync();
            try
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"
SELECT DISTINCT CustomerCode, CustomerName FROM dbo.GarmentBomItems
WHERE CustomerCode IS NOT NULL AND CustomerCode <> ''
ORDER BY CustomerName;";
                using var rd = await cmd.ExecuteReaderAsync();
                while (await rd.ReadAsync())
                {
                    var code = rd.GetString(0);
                    var name = rd.IsDBNull(1) ? code : rd.GetString(1);
                    list.Add(new { code, name });
                }
            }
            finally
            {
                await conn.CloseAsync();
            }

            return Json(new { success = true, data = list });
        }

        [HttpGet]
        public async Task<IActionResult> GetGarmentBomStyles(string customerCode)
        {
            var data = await DistinctGarmentBomValuesAsync("Style", customerCode);
            return Json(new { success = true, data });
        }

        [HttpGet]
        public async Task<IActionResult> GetGarmentBomQualities(string customerCode, string style)
        {
            var data = await DistinctGarmentBomValuesAsync("Quality", customerCode, style);
            return Json(new { success = true, data });
        }

        [HttpGet]
        public async Task<IActionResult> GetGarmentBomColorways(string customerCode, string style, string quality)
        {
            var data = await DistinctGarmentBomValuesAsync("Colorway", customerCode, style, quality);
            return Json(new { success = true, data });
        }

        [HttpGet]
        public async Task<IActionResult> GetGarmentBomTechPackNos(string customerCode, string style, string quality, string colorway)
        {
            var data = await DistinctGarmentBomValuesAsync("TechPackNo", customerCode, style, quality, colorway);
            return Json(new { success = true, data });
        }

        // Shared filter builder for the four dependent dropdowns above.
        // "column" is always one of the hardcoded literals passed by the
        // methods above - never user input - so it's safe to inline into the SQL text.
        private async Task<List<string>> DistinctGarmentBomValuesAsync(string column, string customerCode = null, string style = null, string quality = null, string colorway = null)
        {
            await EnsureSchemaAsync();

            var list = new List<string>();
            var conn = _context.Database.GetDbConnection();
            await conn.OpenAsync();
            try
            {
                using var cmd = conn.CreateCommand();
                var where = new List<string> { $"{column} IS NOT NULL", $"{column} <> ''" };
                if (!string.IsNullOrWhiteSpace(customerCode)) { where.Add("CustomerCode = @CustomerCode"); AddParam(cmd, "@CustomerCode", customerCode); }
                if (!string.IsNullOrWhiteSpace(style)) { where.Add("Style = @Style"); AddParam(cmd, "@Style", style); }
                if (!string.IsNullOrWhiteSpace(quality)) { where.Add("Quality = @Quality"); AddParam(cmd, "@Quality", quality); }
                if (!string.IsNullOrWhiteSpace(colorway)) { where.Add("Colorway = @Colorway"); AddParam(cmd, "@Colorway", colorway); }

                cmd.CommandText = $"SELECT DISTINCT {column} FROM dbo.GarmentBomItems WHERE {string.Join(" AND ", where)} ORDER BY {column};";
                using var rd = await cmd.ExecuteReaderAsync();
                while (await rd.ReadAsync()) list.Add(rd.GetString(0));
            }
            finally
            {
                await conn.CloseAsync();
            }
            return list;
        }

        // Result rows for the View BOM Details tab. ItemCode is derived
        // (not stored) as ItemNo + the digits-only part of ColorCode, e.g.
        // ItemNo "R1234" + ColorCode "8908 Black" => ItemCode "R12348908".
        [HttpGet]
        public async Task<IActionResult> GetGarmentBomDetails(string customerCode, string style, string quality, string colorway, string techPackNo)
        {
            await EnsureSchemaAsync();

            var list = new List<object>();
            var conn = _context.Database.GetDbConnection();
            await conn.OpenAsync();
            try
            {
                using var cmd = conn.CreateCommand();
                var where = new List<string>();
                if (!string.IsNullOrWhiteSpace(customerCode)) { where.Add("CustomerCode = @CustomerCode"); AddParam(cmd, "@CustomerCode", customerCode); }
                if (!string.IsNullOrWhiteSpace(style)) { where.Add("Style = @Style"); AddParam(cmd, "@Style", style); }
                if (!string.IsNullOrWhiteSpace(quality)) { where.Add("Quality = @Quality"); AddParam(cmd, "@Quality", quality); }
                if (!string.IsNullOrWhiteSpace(colorway)) { where.Add("Colorway = @Colorway"); AddParam(cmd, "@Colorway", colorway); }
                if (!string.IsNullOrWhiteSpace(techPackNo)) { where.Add("TechPackNo = @TechPackNo"); AddParam(cmd, "@TechPackNo", techPackNo); }

                cmd.CommandText = "SELECT Section, ItemNo, ColorCode, Description, Qty, UOM FROM dbo.GarmentBomItems" +
                    (where.Count > 0 ? " WHERE " + string.Join(" AND ", where) : "") +
                    " ORDER BY Style, RowNo;";

                using var rd = await cmd.ExecuteReaderAsync();
                while (await rd.ReadAsync())
                {
                    var itemNo = rd.IsDBNull(1) ? "" : rd.GetString(1);
                    var colorCode = rd.IsDBNull(2) ? "" : rd.GetString(2);
                    var colorDigits = Regex.Replace(colorCode, @"[^0-9]", "");
                    var qty = rd.IsDBNull(4) ? 0 : rd.GetDecimal(4);
                    var uom = rd.IsDBNull(5) ? "" : rd.GetString(5);
                    var consumption = (qty.ToString("0.####") + " " + uom).Trim();

                    list.Add(new
                    {
                        Section = rd.IsDBNull(0) ? null : rd.GetString(0),
                        ItemCode = itemNo + colorDigits,
                        Description = rd.IsDBNull(3) ? null : rd.GetString(3),
                        Consumption = consumption,
                        ColorCode = colorCode
                    });
                }
            }
            finally
            {
                await conn.CloseAsync();
            }

            return Json(new { success = true, data = list });
        }

        // ================================================================
        // Add Reconciliation  (BOM Required Qty vs Issued Qty)
        // ================================================================
        [HttpGet]
        public async Task<IActionResult> GetBOMStyles()
        {
            await EnsureSchemaAsync();

            var styles = new List<string>();
            var conn = _context.Database.GetDbConnection();
            await conn.OpenAsync();
            try
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT DISTINCT Style FROM dbo.FabricBOMItems ORDER BY Style;";
                using var rd = await cmd.ExecuteReaderAsync();
                while (await rd.ReadAsync()) styles.Add(rd.GetString(0));
            }
            finally
            {
                await conn.CloseAsync();
            }

            return Json(new { success = true, data = styles });
        }

        [HttpGet]
        public async Task<IActionResult> GetReconciliationPreview(string style)
        {
            if (string.IsNullOrWhiteSpace(style))
                return Json(new { success = false, message = "Style is required." });

            await EnsureSchemaAsync();

            var bomItems = await RawQueryBOMItems(style);
            if (bomItems.Count == 0)
                return Json(new { success = false, message = $"No BOM uploaded yet for style: {style}" });

            // NOTE: Fabric Issuing records are not tagged with a Style, so
            // Issued Qty here is the item's total issued quantity across ALL
            // styles/issuances - the closest figure available from existing data.
            var itemCodes = bomItems.Select(b => b.ItemCode).ToList();
            var issuedByItem = await _context.IssuingDetails
                .Where(d => itemCodes.Contains(d.ItemCode))
                .GroupBy(d => d.ItemCode)
                .Select(g => new { ItemCode = g.Key, Issued = g.Sum(x => x.Quantity) })
                .ToDictionaryAsync(x => x.ItemCode, x => x.Issued);

            var result = bomItems.Select(b =>
            {
                var issued = issuedByItem.TryGetValue(b.ItemCode, out var q) ? q : 0m;
                return new
                {
                    b.ItemCode,
                    b.ItemName,
                    b.UOM,
                    RequiredQty = b.RequiredQty,
                    IssuedQty = issued,
                    VarianceQty = issued - b.RequiredQty
                };
            }).ToList();

            return Json(new { success = true, data = result });
        }

        public class SaveReconciliationRequest
        {
            public string Style { get; set; }
            public string Remarks { get; set; }
        }

        [HttpPost]
        public async Task<IActionResult> SaveReconciliation([FromBody] SaveReconciliationRequest request)
        {
            if (request == null || string.IsNullOrWhiteSpace(request.Style))
                return Json(new { success = false, message = "Style is required." });

            await EnsureSchemaAsync();

            var bomItems = await RawQueryBOMItems(request.Style);
            if (bomItems.Count == 0)
                return Json(new { success = false, message = $"No BOM uploaded yet for style: {request.Style}" });

            var itemCodes = bomItems.Select(b => b.ItemCode).ToList();
            var issuedByItem = await _context.IssuingDetails
                .Where(d => itemCodes.Contains(d.ItemCode))
                .GroupBy(d => d.ItemCode)
                .Select(g => new { ItemCode = g.Key, Issued = g.Sum(x => x.Quantity) })
                .ToDictionaryAsync(x => x.ItemCode, x => x.Issued);

            var currentUser = User.Identity?.Name ?? "System";
            var conn = _context.Database.GetDbConnection();
            await conn.OpenAsync();
            try
            {
                int reconId;
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = @"
INSERT INTO dbo.FabricReconciliations (Style, Remarks, CreatedBy, CreatedDate)
VALUES (@Style, @Remarks, @User, GETDATE());
SELECT CAST(SCOPE_IDENTITY() AS int);";
                    AddParam(cmd, "@Style", request.Style);
                    AddParam(cmd, "@Remarks", (object)request.Remarks ?? DBNull.Value);
                    AddParam(cmd, "@User", currentUser);
                    reconId = Convert.ToInt32(await cmd.ExecuteScalarAsync());
                }

                foreach (var b in bomItems)
                {
                    var issued = issuedByItem.TryGetValue(b.ItemCode, out var q) ? q : 0m;
                    using var cmd = conn.CreateCommand();
                    cmd.CommandText = @"
INSERT INTO dbo.FabricReconciliationDetails (ReconciliationId, ItemCode, ItemName, UOM, RequiredQty, IssuedQty, VarianceQty)
VALUES (@ReconId, @ItemCode, @ItemName, @UOM, @RequiredQty, @IssuedQty, @VarianceQty);";
                    AddParam(cmd, "@ReconId", reconId);
                    AddParam(cmd, "@ItemCode", b.ItemCode);
                    AddParam(cmd, "@ItemName", (object)b.ItemName ?? DBNull.Value);
                    AddParam(cmd, "@UOM", (object)b.UOM ?? DBNull.Value);
                    AddParam(cmd, "@RequiredQty", b.RequiredQty);
                    AddParam(cmd, "@IssuedQty", issued);
                    AddParam(cmd, "@VarianceQty", issued - b.RequiredQty);
                    await cmd.ExecuteNonQueryAsync();
                }

                return Json(new { success = true, message = $"Reconciliation saved for style {request.Style} ({bomItems.Count} item(s))." });
            }
            finally
            {
                await conn.CloseAsync();
            }
        }

        // style is optional here - an empty/blank value returns saved
        // reconciliations for every style, which is what the "View
        // Reconciliation" tab shows by default.
        [HttpGet]
        public async Task<IActionResult> GetReconciliationHistory(string style)
        {
            await EnsureSchemaAsync();

            var list = new List<object>();
            var conn = _context.Database.GetDbConnection();
            await conn.OpenAsync();
            try
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"
SELECT h.Id, h.Style, h.Remarks, h.CreatedBy, h.CreatedDate,
       (SELECT COUNT(*) FROM dbo.FabricReconciliationDetails d WHERE d.ReconciliationId = h.Id) AS ItemCount
FROM dbo.FabricReconciliations h
WHERE (@Style IS NULL OR h.Style = @Style)
ORDER BY h.CreatedDate DESC;";
                AddParam(cmd, "@Style", string.IsNullOrWhiteSpace(style) ? null : style);
                using var rd = await cmd.ExecuteReaderAsync();
                while (await rd.ReadAsync())
                {
                    list.Add(new
                    {
                        Id = rd.GetInt32(0),
                        Style = rd.GetString(1),
                        Remarks = rd.IsDBNull(2) ? null : rd.GetString(2),
                        CreatedBy = rd.IsDBNull(3) ? null : rd.GetString(3),
                        CreatedDate = rd.GetDateTime(4).ToString("dd-MMM-yyyy HH:mm"),
                        ItemCount = rd.GetInt32(5)
                    });
                }
            }
            finally
            {
                await conn.CloseAsync();
            }

            return Json(new { success = true, data = list });
        }

        [HttpGet]
        public async Task<IActionResult> GetReconciliationDetails(int id)
        {
            await EnsureSchemaAsync();

            object header = null;
            var lines = new List<object>();
            var conn = _context.Database.GetDbConnection();
            await conn.OpenAsync();
            try
            {
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "SELECT Id, Style, Remarks, CreatedBy, CreatedDate FROM dbo.FabricReconciliations WHERE Id = @Id;";
                    AddParam(cmd, "@Id", id);
                    using var rd = await cmd.ExecuteReaderAsync();
                    if (await rd.ReadAsync())
                    {
                        header = new
                        {
                            Id = rd.GetInt32(0),
                            Style = rd.GetString(1),
                            Remarks = rd.IsDBNull(2) ? null : rd.GetString(2),
                            CreatedBy = rd.IsDBNull(3) ? null : rd.GetString(3),
                            CreatedDate = rd.GetDateTime(4).ToString("dd-MMM-yyyy HH:mm")
                        };
                    }
                }

                if (header == null)
                    return Json(new { success = false, message = "Reconciliation not found." });

                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "SELECT ItemCode, ItemName, UOM, RequiredQty, IssuedQty, VarianceQty FROM dbo.FabricReconciliationDetails WHERE ReconciliationId = @Id ORDER BY ItemCode;";
                    AddParam(cmd, "@Id", id);
                    using var rd = await cmd.ExecuteReaderAsync();
                    while (await rd.ReadAsync())
                    {
                        lines.Add(new
                        {
                            ItemCode = rd.GetString(0),
                            ItemName = rd.IsDBNull(1) ? null : rd.GetString(1),
                            UOM = rd.IsDBNull(2) ? null : rd.GetString(2),
                            RequiredQty = rd.GetDecimal(3),
                            IssuedQty = rd.GetDecimal(4),
                            VarianceQty = rd.GetDecimal(5)
                        });
                    }
                }
            }
            finally
            {
                await conn.CloseAsync();
            }

            return Json(new { success = true, header, data = lines });
        }

        // ================================================================
        // Roll Reconciliation (MRN-based, per-roll layer/usage entry)
        // ================================================================
        private async Task EnsureRollReconciliationSchemaAsync()
        {
            const string sql = @"
IF OBJECT_ID('dbo.FabricRollReconciliations', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.FabricRollReconciliations (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        MRNNo NVARCHAR(50) NOT NULL,
        PO NVARCHAR(200) NULL,
        StyleNo NVARCHAR(200) NULL,
        TotalReceiveQty DECIMAL(18,2) NOT NULL DEFAULT 0,
        BalanceToReceive DECIMAL(18,2) NOT NULL DEFAULT 0,
        MarkerRefNo NVARCHAR(100) NULL,
        ReconDate DATETIME2 NOT NULL DEFAULT GETDATE(),
        LayerLength DECIMAL(18,2) NOT NULL DEFAULT 0,
        LayerWidth DECIMAL(18,2) NOT NULL DEFAULT 0,
        CreatedBy NVARCHAR(100) NULL,
        CreatedDate DATETIME2 NOT NULL DEFAULT GETDATE()
    );
END;

IF OBJECT_ID('dbo.FabricRollReconciliationDetails', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.FabricRollReconciliationDetails (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        HeaderId INT NOT NULL,
        BarcodeNo NVARCHAR(50) NOT NULL,
        RollNo NVARCHAR(50) NULL,
        ItemCode NVARCHAR(50) NOT NULL,
        ItemDescription NVARCHAR(200) NULL,
        Qty DECIMAL(18,2) NOT NULL DEFAULT 0,
        Layers INT NOT NULL DEFAULT 0,
        UsedAmount DECIMAL(18,2) NOT NULL DEFAULT 0,
        Balance DECIMAL(18,2) NOT NULL DEFAULT 0,
        UsableLayers INT NOT NULL DEFAULT 0,
        DifferenceQty DECIMAL(18,2) NOT NULL DEFAULT 0,
        CONSTRAINT FK_FabricRollReconciliationDetails_Header FOREIGN KEY (HeaderId)
            REFERENCES dbo.FabricRollReconciliations(Id) ON DELETE CASCADE
    );
END;

IF OBJECT_ID('dbo.FabricRollReconciliationDetails', 'U') IS NOT NULL AND COL_LENGTH('dbo.FabricRollReconciliationDetails', 'UsableLayers') IS NULL
BEGIN
    ALTER TABLE dbo.FabricRollReconciliationDetails ADD UsableLayers INT NOT NULL CONSTRAINT DF_FabricRollReconciliationDetails_UsableLayers DEFAULT 0;
    ALTER TABLE dbo.FabricRollReconciliationDetails DROP CONSTRAINT DF_FabricRollReconciliationDetails_UsableLayers;
END;";
            await _context.Database.ExecuteSqlRawAsync(sql);
        }

        [HttpGet]
        public async Task<IActionResult> GetMRNList()
        {
            var list = await _context.MRNMasters
                .OrderByDescending(m => m.MRNDate)
                .Select(m => m.MRNNo)
                .Distinct()
                .ToListAsync();
            return Json(new { success = true, data = list });
        }

        // "All POs" choice in the PO dropdowns: a combined-PO MRN is reconciled in one go
        // across every Buyer PO on it instead of one PO at a time.
        private const string AllPOs = "__ALL__";
        private static bool IsAllPOs(string po) => string.Equals(po, AllPOs, StringComparison.Ordinal);

        private async Task<List<string>> GetMrnPOsAsync(int mrnId) =>
            await _context.MRNDetails
                .Where(d => d.MRNId == mrnId && d.BuyerPO != null && d.BuyerPO != "")
                .Select(d => d.BuyerPO)
                .Distinct()
                .OrderBy(x => x)
                .ToListAsync();

        // PO dropdown for the selected MRN - distinct Buyer POs requested on that MRN.
        [HttpGet]
        public async Task<IActionResult> GetMRNPOList(string mrnNo)
        {
            if (string.IsNullOrWhiteSpace(mrnNo))
                return Json(new { success = false, message = "MRN No is required." });

            try
            {
                var mrnId = await GetMRNIdAsync(mrnNo);
                if (mrnId == null)
                    return Json(new { success = false, message = "MRN not found." });

                var pos = await _context.MRNDetails
                    .Where(d => d.MRNId == mrnId.Value && d.BuyerPO != null && d.BuyerPO != "")
                    .Select(d => d.BuyerPO)
                    .Distinct()
                    .ToListAsync();

                return Json(new { success = true, data = pos });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in GetMRNPOList for MRN {MrnNo}", mrnNo);
                return Json(new { success = false, message = "Error: " + ex.Message });
            }
        }

        // MRNMasters rows in this DB don't consistently have MRNDate/CreatedDate
        // populated, and those are non-nullable DateTime in the C# model - loading
        // the full entity via FirstOrDefaultAsync throws SqlNullValueException
        // ("Data is Null...") when those columns are NULL. Project just the id instead.
        private async Task<int?> GetMRNIdAsync(string mrnNo)
        {
            return await _context.MRNMasters
                .Where(m => m.MRNNo == mrnNo)
                .Select(m => (int?)m.MRNId)
                .FirstOrDefaultAsync();
        }

        // Header fields for the selected MRN + Buyer PO: Style No and Marker
        // Ref No come straight off MRNDetails; Total Receive Qty is the
        // requested quantity (TotalRequest) for that MRN/PO; Balance to
        // Receive = PO Qty (summed from PODetails via POMasters) minus that.
        [HttpGet]
        public async Task<IActionResult> GetMRNPODetails(string mrnNo, string buyerPO)
        {
            if (string.IsNullOrWhiteSpace(mrnNo) || string.IsNullOrWhiteSpace(buyerPO))
                return Json(new { success = false, message = "MRN No and Buyer PO are required." });

            try
            {
                var mrnId = await GetMRNIdAsync(mrnNo);
                if (mrnId == null)
                    return Json(new { success = false, message = "MRN not found." });

                // Projected (not the full entity) so a NULL in some other
                // non-nullable numeric column on this row can't blow up the query.
                bool allPOs = IsAllPOs(buyerPO);
                var details = await _context.MRNDetails
                    .Where(d => d.MRNId == mrnId.Value && (allPOs || d.BuyerPO == buyerPO))
                    .Select(d => new { d.Model, d.MakerRefNo, d.TotalRequest, d.BuyerPO })
                    .ToListAsync();

                if (details.Count == 0)
                    return Json(new { success = false, message = "No MRN detail found for this Buyer PO." });

                // All POs: a combined MRN can span styles / marker refs - list each once
                string JoinDistinct(IEnumerable<string> v) => string.Join(", ", v.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()).Distinct(StringComparer.OrdinalIgnoreCase));
                var style = JoinDistinct(details.Select(d => d.Model));
                var markerRefNo = JoinDistinct(details.Select(d => d.MakerRefNo));
                var totalReceiveQty = details.Sum(d => d.TotalRequest);

                var poList = details.Select(d => d.BuyerPO).Where(x => !string.IsNullOrEmpty(x)).Distinct().ToList();
                var poMasterIds = await _context.POMasters
                    .Where(p => poList.Contains(p.BuyerPO))
                    .Select(p => p.Id)
                    .ToListAsync();
                var poQty = poMasterIds.Count == 0
                    ? 0m
                    : await _context.PODetails.Where(pd => poMasterIds.Contains(pd.POMasterId)).SumAsync(pd => (decimal)pd.OrderQty);

                return Json(new
                {
                    success = true,
                    data = new
                    {
                        style,
                        markerRefNo,
                        totalReceiveQty,
                        poQty,
                        balanceToReceive = poQty - totalReceiveQty
                    }
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in GetMRNPODetails for MRN {MrnNo}, PO {BuyerPO}", mrnNo, buyerPO);
                return Json(new { success = false, message = "Error: " + ex.Message });
            }
        }

        // Rolls available for this MRN + Buyer PO - pulled from the existing
        // Barcoding (Invoice) data, matched by Item Code since there's no
        // direct roll-to-MRN link in the schema.
        [HttpGet]
        public async Task<IActionResult> GetRollsForMRN(string mrnNo, string buyerPO)
        {
            if (string.IsNullOrWhiteSpace(mrnNo) || string.IsNullOrWhiteSpace(buyerPO))
                return Json(new { success = false, message = "MRN No and Buyer PO are required." });

            try
            {
                var mrnId = await GetMRNIdAsync(mrnNo);
                if (mrnId == null)
                    return Json(new { success = false, message = "MRN not found." });

                bool allPOs = IsAllPOs(buyerPO);
                var itemCodes = await _context.MRNDetails
                    .Where(d => d.MRNId == mrnId.Value && (allPOs || d.BuyerPO == buyerPO))
                    .Select(d => d.ItemCode)
                    .Distinct()
                    .ToListAsync();

                var itemIds = await _context.ItemMaster
                    .Where(i => itemCodes.Contains(i.ItemCode) && i.ItemID != null)
                    .Select(i => i.ItemID.Value)
                    .ToListAsync();

                var rolls = await _context.InvoiceItemDetails
                    .Where(ii => itemIds.Contains(ii.ItemID) && ii.SequenceNumber != "")
                    .Select(ii => new { barcode = ii.SequenceNumber, rollNo = ii.RollNumber, itemId = ii.ItemID, qty = ii.QtyMTS ?? 0 })
                    .ToListAsync();

                var itemLookup = await _context.ItemMaster
                    .Where(i => itemIds.Contains(i.ItemID.Value))
                    .ToDictionaryAsync(i => i.ItemID.Value, i => new { i.ItemCode, i.ItemName });

                var result = rolls.Select(r =>
                {
                    itemLookup.TryGetValue(r.itemId, out var it);
                    return new
                    {
                        r.barcode,
                        r.rollNo,
                        r.qty,
                        itemCode = it?.ItemCode ?? "",
                        itemName = it?.ItemName ?? ""
                    };
                }).ToList();

                return Json(new { success = true, data = result });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in GetRollsForMRN for MRN {MrnNo}, PO {BuyerPO}", mrnNo, buyerPO);
                return Json(new { success = false, message = "Error: " + ex.Message });
            }
        }

        [HttpGet]
        public async Task<IActionResult> GetRollByBarcode(string barcode)
        {
            if (string.IsNullOrWhiteSpace(barcode))
                return Json(new { success = false, message = "Barcode is required." });

            try
            {
                var invoiceItem = await _context.InvoiceItemDetails.FirstOrDefaultAsync(ii => ii.SequenceNumber == barcode);
                if (invoiceItem == null)
                    return Json(new { success = false, message = "Roll barcode not found." });

                var item = await _context.ItemMaster.FirstOrDefaultAsync(i => i.ItemID == invoiceItem.ItemID);

                return Json(new
                {
                    success = true,
                    data = new
                    {
                        barcode,
                        rollNo = invoiceItem.RollNumber,
                        itemCode = item?.ItemCode ?? "",
                        itemName = item?.ItemName ?? "",
                        qty = invoiceItem.QtyMTS ?? 0
                    }
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in GetRollByBarcode for barcode {Barcode}", barcode);
                return Json(new { success = false, message = "Error: " + ex.Message });
            }
        }

        public class RollReconciliationLineRequest
        {
            public string BarcodeNo { get; set; }
            public string RollNo { get; set; }
            public string ItemCode { get; set; }
            public string ItemDescription { get; set; }
            public decimal Qty { get; set; }
            public int Layers { get; set; }
            public decimal UsedAmount { get; set; }
            public decimal Balance { get; set; }
            public int UsableLayers { get; set; }
        }

        public class SaveRollReconciliationRequest
        {
            public string MRNNo { get; set; }
            public string PO { get; set; }
            public string StyleNo { get; set; }
            public decimal TotalReceiveQty { get; set; }
            public decimal BalanceToReceive { get; set; }
            public string MarkerRefNo { get; set; }
            public decimal LayerLength { get; set; }
            public decimal LayerWidth { get; set; }
            public List<RollReconciliationLineRequest> Lines { get; set; } = new();
        }

        [HttpPost]
        public async Task<IActionResult> SaveRollReconciliation([FromBody] SaveRollReconciliationRequest request)
        {
            if (request == null || string.IsNullOrWhiteSpace(request.MRNNo))
                return Json(new { success = false, message = "MRN No is required." });

            if (request.Lines == null || request.Lines.Count == 0)
                return Json(new { success = false, message = "Add at least one roll before saving." });

            await EnsureRollReconciliationSchemaAsync();

            // "All POs" is saved as the list of Buyer POs it covered
            if (IsAllPOs(request.PO))
            {
                var allMrnId = await GetMRNIdAsync(request.MRNNo);
                var pos = allMrnId == null ? new List<string>() : await GetMrnPOsAsync(allMrnId.Value);
                var joined = string.Join(", ", pos);
                request.PO = joined.Length > 200 ? joined.Substring(0, 200) : joined;   // PO column is NVARCHAR(200)
            }

            var currentUser = User.Identity?.Name ?? "System";
            var conn = _context.Database.GetDbConnection();
            await conn.OpenAsync();
            try
            {
                int headerId;
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = @"
INSERT INTO dbo.FabricRollReconciliations
    (MRNNo, PO, StyleNo, TotalReceiveQty, BalanceToReceive, MarkerRefNo, ReconDate, LayerLength, LayerWidth, CreatedBy, CreatedDate)
VALUES
    (@MRNNo, @PO, @StyleNo, @TotalReceiveQty, @BalanceToReceive, @MarkerRefNo, GETDATE(), @LayerLength, @LayerWidth, @User, GETDATE());
SELECT CAST(SCOPE_IDENTITY() AS int);";
                    AddParam(cmd, "@MRNNo", request.MRNNo);
                    AddParam(cmd, "@PO", (object)request.PO ?? DBNull.Value);
                    AddParam(cmd, "@StyleNo", (object)request.StyleNo ?? DBNull.Value);
                    AddParam(cmd, "@TotalReceiveQty", request.TotalReceiveQty);
                    AddParam(cmd, "@BalanceToReceive", request.BalanceToReceive);
                    AddParam(cmd, "@MarkerRefNo", (object)request.MarkerRefNo ?? DBNull.Value);
                    AddParam(cmd, "@LayerLength", request.LayerLength);
                    AddParam(cmd, "@LayerWidth", request.LayerWidth);
                    AddParam(cmd, "@User", currentUser);
                    headerId = Convert.ToInt32(await cmd.ExecuteScalarAsync());
                }

                foreach (var line in request.Lines)
                {
                    // Difference = (Total Used Amount + Balance) - Roll Yardage (Qty),
                    // matching the on-screen Roll Reconciliation table's formula.
                    var difference = (line.UsedAmount + line.Balance) - line.Qty;
                    using var cmd = conn.CreateCommand();
                    cmd.CommandText = @"
INSERT INTO dbo.FabricRollReconciliationDetails
    (HeaderId, BarcodeNo, RollNo, ItemCode, ItemDescription, Qty, Layers, UsedAmount, Balance, UsableLayers, DifferenceQty)
VALUES
    (@HeaderId, @BarcodeNo, @RollNo, @ItemCode, @ItemDescription, @Qty, @Layers, @UsedAmount, @Balance, @UsableLayers, @DifferenceQty);";
                    AddParam(cmd, "@HeaderId", headerId);
                    AddParam(cmd, "@BarcodeNo", line.BarcodeNo);
                    AddParam(cmd, "@RollNo", (object)line.RollNo ?? DBNull.Value);
                    AddParam(cmd, "@ItemCode", line.ItemCode);
                    AddParam(cmd, "@ItemDescription", (object)line.ItemDescription ?? DBNull.Value);
                    AddParam(cmd, "@Qty", line.Qty);
                    AddParam(cmd, "@Layers", line.Layers);
                    AddParam(cmd, "@UsedAmount", line.UsedAmount);
                    AddParam(cmd, "@Balance", line.Balance);
                    AddParam(cmd, "@UsableLayers", line.UsableLayers);
                    AddParam(cmd, "@DifferenceQty", difference);
                    await cmd.ExecuteNonQueryAsync();
                }

                return Json(new { success = true, message = $"Roll reconciliation saved for MRN {request.MRNNo} ({request.Lines.Count} roll(s))." });
            }
            finally
            {
                await conn.CloseAsync();
            }
        }

        // ================================================================
        // End Cut Recutting (recuts a roll's leftover Balance from Roll
        // Reconciliation with a new, usually shorter, marker). A roll can be
        // recut more than once - Available Balance always subtracts every
        // recut already saved against that barcode, so it keeps shrinking
        // until it's fully used up.
        // ================================================================
        private async Task EnsureEndCutRecutSchemaAsync()
        {
            const string sql = @"
IF OBJECT_ID('dbo.FabricEndCutRecuts', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.FabricEndCutRecuts (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        MRNNo NVARCHAR(50) NOT NULL,
        RecutDate DATETIME2 NOT NULL DEFAULT GETDATE(),
        CreatedBy NVARCHAR(100) NULL,
        CreatedDate DATETIME2 NOT NULL DEFAULT GETDATE()
    );
END;

IF OBJECT_ID('dbo.FabricEndCutRecutDetails', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.FabricEndCutRecutDetails (
        Id INT IDENTITY(1,1) PRIMARY KEY,
        HeaderId INT NOT NULL,
        BarcodeNo NVARCHAR(50) NOT NULL,
        RollNo NVARCHAR(50) NULL,
        ItemCode NVARCHAR(50) NOT NULL,
        ItemDescription NVARCHAR(200) NULL,
        PO NVARCHAR(200) NULL,
        RollQty DECIMAL(18,2) NOT NULL DEFAULT 0,
        UsedQty DECIMAL(18,2) NOT NULL DEFAULT 0,
        Balance DECIMAL(18,2) NOT NULL DEFAULT 0,
        DifferenceQty DECIMAL(18,2) NOT NULL DEFAULT 0,
        AvailableBalance DECIMAL(18,2) NOT NULL DEFAULT 0,
        NewMarkerLength DECIMAL(18,2) NOT NULL DEFAULT 0,
        PlyCount INT NOT NULL DEFAULT 0,
        CutPieceUsage DECIMAL(18,2) NOT NULL DEFAULT 0,
        EndCutBalance DECIMAL(18,2) NOT NULL DEFAULT 0,
        CONSTRAINT FK_FabricEndCutRecutDetails_Header FOREIGN KEY (HeaderId)
            REFERENCES dbo.FabricEndCutRecuts(Id) ON DELETE CASCADE
    );
END;";
            await _context.Database.ExecuteSqlRawAsync(sql);
        }

        // Item Codes requested on this MRN + Buyer PO - straight off
        // MRNMasters/MRNDetails (same lookup GetMRNPODetails/GetRollsForMRN
        // use), not off any Roll Reconciliation data. This drives the Item
        // Code dropdown as soon as a PO is picked, whether or not that
        // MRN/PO has been through Roll Reconciliation yet - the Roll No
        // dropdown after it is what actually needs a saved balance to recut.
        [HttpGet]
        public async Task<IActionResult> GetItemCodesForRecut(string mrnNo, string po)
        {
            if (string.IsNullOrWhiteSpace(mrnNo) || string.IsNullOrWhiteSpace(po))
                return Json(new { success = false, message = "MRN No and PO are required." });

            try
            {
                var mrnId = await GetMRNIdAsync(mrnNo);
                if (mrnId == null)
                    return Json(new { success = false, message = "MRN not found." });

                bool allPOs = IsAllPOs(po);
                var items = await _context.MRNDetails
                    .Where(d => d.MRNId == mrnId.Value && (allPOs || d.BuyerPO == po))
                    .GroupBy(d => new { d.ItemCode, d.ItemName })
                    .Select(g => new { g.Key.ItemCode, g.Key.ItemName, Qty = g.Sum(x => x.TotalRequest) })
                    .OrderBy(x => x.ItemCode)
                    .ToListAsync();

                return Json(new { success = true, data = items });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in GetItemCodesForRecut for MRN {MrnNo}, PO {Po}", mrnNo, po);
                return Json(new { success = false, message = "Error: " + ex.Message });
            }
        }

        // Looks up one roll directly by the Roll No or Barcode No the user
        // typed or scanned into the Roll No field - deliberately NOT filtered
        // by MRN/PO/Item Code, since Roll No is a standalone manual/scan entry
        // with no connection to those dropdowns. Available Balance is that
        // roll's Roll Reconciliation Balance minus everything already recut
        // against it. If more than one saved roll shares the typed code, the
        // one with the most balance left wins.
        [HttpGet]
        public async Task<IActionResult> GetRollForRecut(string code)
        {
            if (string.IsNullOrWhiteSpace(code))
                return Json(new { success = false, message = "Roll No / Barcode is required." });

            await EnsureRollReconciliationSchemaAsync();
            await EnsureEndCutRecutSchemaAsync();

            var conn = _context.Database.GetDbConnection();
            await conn.OpenAsync();
            try
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = @"
SELECT TOP 1 d.BarcodeNo, d.RollNo, d.ItemCode, d.ItemDescription, h.PO,
       d.Qty, d.UsedAmount, d.Balance, d.DifferenceQty,
       d.Balance - ISNULL(rc.RecutUsed, 0) AS AvailableBalance
FROM dbo.FabricRollReconciliationDetails d
INNER JOIN dbo.FabricRollReconciliations h ON h.Id = d.HeaderId
OUTER APPLY (
    SELECT SUM(rd.CutPieceUsage) AS RecutUsed
    FROM dbo.FabricEndCutRecutDetails rd
    WHERE rd.BarcodeNo = d.BarcodeNo
) rc
WHERE d.BarcodeNo = @Code OR d.RollNo = @Code
ORDER BY (d.Balance - ISNULL(rc.RecutUsed, 0)) DESC, h.Id DESC;";
                AddParam(cmd, "@Code", code.Trim());

                using var rd = await cmd.ExecuteReaderAsync();
                if (!await rd.ReadAsync())
                    return Json(new { success = false, message = $"Roll No / Barcode '{code}' not found." });

                var availableBalance = rd.GetDecimal(9);
                if (availableBalance <= 0)
                    return Json(new { success = false, message = $"Roll No / Barcode '{code}' has no remaining End Cut Balance." });

                return Json(new
                {
                    success = true,
                    data = new
                    {
                        barcode = rd.GetString(0),
                        rollNo = rd.IsDBNull(1) ? null : rd.GetString(1),
                        itemCode = rd.GetString(2),
                        itemName = rd.IsDBNull(3) ? null : rd.GetString(3),
                        po = rd.IsDBNull(4) ? null : rd.GetString(4),
                        qty = rd.GetDecimal(5),
                        usedAmount = rd.GetDecimal(6),
                        balance = rd.GetDecimal(7),
                        differenceQty = rd.GetDecimal(8),
                        availableBalance
                    }
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in GetRollForRecut for code {Code}", code);
                return Json(new { success = false, message = "Error: " + ex.Message });
            }
            finally
            {
                await conn.CloseAsync();
            }
        }

        public class EndCutRecutLineRequest
        {
            public string BarcodeNo { get; set; }
            public string RollNo { get; set; }
            public string ItemCode { get; set; }
            public string ItemDescription { get; set; }
            public string PO { get; set; }
            public decimal RollQty { get; set; }
            public decimal UsedQty { get; set; }
            public decimal Balance { get; set; }
            public decimal DifferenceQty { get; set; }
            public decimal AvailableBalance { get; set; }
            public decimal NewMarkerLength { get; set; }
            public int PlyCount { get; set; }
            public decimal CutPieceUsage { get; set; }
            public decimal EndCutBalance { get; set; }
        }

        public class SaveEndCutRecutRequest
        {
            public string MRNNo { get; set; }
            public DateTime? RecutDate { get; set; }
            public List<EndCutRecutLineRequest> Lines { get; set; } = new();
        }

        [HttpPost]
        public async Task<IActionResult> SaveEndCutRecut([FromBody] SaveEndCutRecutRequest request)
        {
            if (request == null || string.IsNullOrWhiteSpace(request.MRNNo))
                return Json(new { success = false, message = "MRN No is required." });

            if (request.Lines == null || request.Lines.Count == 0)
                return Json(new { success = false, message = "Add at least one roll before saving." });

            foreach (var line in request.Lines)
            {
                if (line.CutPieceUsage > line.AvailableBalance)
                    return Json(new { success = false, message = $"Cut Piece Usage exceeds Available Balance for Roll No {line.RollNo}." });
            }

            await EnsureEndCutRecutSchemaAsync();

            var currentUser = User.Identity?.Name ?? "System";
            var conn = _context.Database.GetDbConnection();
            await conn.OpenAsync();
            try
            {
                int headerId;
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = @"
INSERT INTO dbo.FabricEndCutRecuts (MRNNo, RecutDate, CreatedBy, CreatedDate)
VALUES (@MRNNo, @RecutDate, @User, GETDATE());
SELECT CAST(SCOPE_IDENTITY() AS int);";
                    AddParam(cmd, "@MRNNo", request.MRNNo);
                    AddParam(cmd, "@RecutDate", (object)request.RecutDate ?? DBNull.Value);
                    AddParam(cmd, "@User", currentUser);
                    headerId = Convert.ToInt32(await cmd.ExecuteScalarAsync());
                }

                foreach (var line in request.Lines)
                {
                    using var cmd = conn.CreateCommand();
                    cmd.CommandText = @"
INSERT INTO dbo.FabricEndCutRecutDetails
    (HeaderId, BarcodeNo, RollNo, ItemCode, ItemDescription, PO, RollQty, UsedQty, Balance, DifferenceQty,
     AvailableBalance, NewMarkerLength, PlyCount, CutPieceUsage, EndCutBalance)
VALUES
    (@HeaderId, @BarcodeNo, @RollNo, @ItemCode, @ItemDescription, @PO, @RollQty, @UsedQty, @Balance, @DifferenceQty,
     @AvailableBalance, @NewMarkerLength, @PlyCount, @CutPieceUsage, @EndCutBalance);";
                    AddParam(cmd, "@HeaderId", headerId);
                    AddParam(cmd, "@BarcodeNo", line.BarcodeNo);
                    AddParam(cmd, "@RollNo", (object)line.RollNo ?? DBNull.Value);
                    AddParam(cmd, "@ItemCode", line.ItemCode);
                    AddParam(cmd, "@ItemDescription", (object)line.ItemDescription ?? DBNull.Value);
                    AddParam(cmd, "@PO", (object)line.PO ?? DBNull.Value);
                    AddParam(cmd, "@RollQty", line.RollQty);
                    AddParam(cmd, "@UsedQty", line.UsedQty);
                    AddParam(cmd, "@Balance", line.Balance);
                    AddParam(cmd, "@DifferenceQty", line.DifferenceQty);
                    AddParam(cmd, "@AvailableBalance", line.AvailableBalance);
                    AddParam(cmd, "@NewMarkerLength", line.NewMarkerLength);
                    AddParam(cmd, "@PlyCount", line.PlyCount);
                    AddParam(cmd, "@CutPieceUsage", line.CutPieceUsage);
                    AddParam(cmd, "@EndCutBalance", line.EndCutBalance);
                    await cmd.ExecuteNonQueryAsync();
                }

                return Json(new { success = true, message = $"End cut recutting saved for MRN {request.MRNNo} ({request.Lines.Count} roll(s))." });
            }
            finally
            {
                await conn.CloseAsync();
            }
        }

        // ================================================================
        // Reconciliation Summary (MRN + PO -> one row per item, combining
        // the BOM's planned consumption with the Roll Reconciliation
        // actuals saved for that MRN/PO).
        // ================================================================
        private async Task<List<object>> BuildReconciliationSummaryAsync(string mrnNo, string buyerPO)
        {
            var mrnId = await GetMRNIdAsync(mrnNo);
            if (mrnId == null)
                throw new InvalidOperationException("MRN not found.");

            var mrnItems = await _context.MRNDetails
                .Where(d => d.MRNId == mrnId.Value && d.BuyerPO == buyerPO)
                .Select(d => new { d.ItemCode, d.ItemName, d.Model, d.OrderQty })
                .ToListAsync();

            if (mrnItems.Count == 0)
                throw new InvalidOperationException("No MRN detail found for this Buyer PO.");

            var style = mrnItems.Select(m => m.Model).FirstOrDefault(s => !string.IsNullOrWhiteSpace(s)) ?? "";
            var itemCodes = mrnItems.Select(m => m.ItemCode).Distinct().ToList();

            await EnsureSchemaAsync();
            var bomByItem = (await RawQueryBOMItems(style))
                .Where(b => itemCodes.Contains(b.ItemCode))
                .ToDictionary(b => b.ItemCode, b => b.RequiredQty);

            await EnsureRollReconciliationSchemaAsync();

            var actualByItem = new Dictionary<string, (decimal Qty, decimal Used, decimal Balance)>();
            decimal markerCons = 0;

            var conn = _context.Database.GetDbConnection();
            await conn.OpenAsync();
            try
            {
                using (var cmd = conn.CreateCommand())
                {
                    // Actuals come from every roll reconciliation saved for this
                    // MRN/PO, summed per item code.
                    cmd.CommandText = @"
SELECT d.ItemCode, SUM(d.Qty) AS Qty, SUM(d.UsedAmount) AS Used, SUM(d.Balance) AS Balance
FROM dbo.FabricRollReconciliationDetails d
INNER JOIN dbo.FabricRollReconciliations h ON h.Id = d.HeaderId
WHERE h.MRNNo = @MRNNo AND h.PO = @PO
GROUP BY d.ItemCode;";
                    AddParam(cmd, "@MRNNo", mrnNo);
                    AddParam(cmd, "@PO", buyerPO);
                    using var rd = await cmd.ExecuteReaderAsync();
                    while (await rd.ReadAsync())
                    {
                        actualByItem[rd.GetString(0)] = (
                            rd.IsDBNull(1) ? 0 : rd.GetDecimal(1),
                            rd.IsDBNull(2) ? 0 : rd.GetDecimal(2),
                            rd.IsDBNull(3) ? 0 : rd.GetDecimal(3));
                    }
                }

                using (var cmd = conn.CreateCommand())
                {
                    // Marker Consumption = the Layer Length entered on the Roll
                    // Reconciliation tab for this MRN/PO (the marker's per-layer
                    // fabric length) - same figure for every item on this PO,
                    // taken from the most recently saved header.
                    cmd.CommandText = @"
SELECT TOP 1 LayerLength FROM dbo.FabricRollReconciliations
WHERE MRNNo = @MRNNo AND PO = @PO
ORDER BY CreatedDate DESC;";
                    AddParam(cmd, "@MRNNo", mrnNo);
                    AddParam(cmd, "@PO", buyerPO);
                    var result = await cmd.ExecuteScalarAsync();
                    markerCons = result == null || result == DBNull.Value ? 0 : Convert.ToDecimal(result);
                }
            }
            finally
            {
                await conn.CloseAsync();
            }

            return mrnItems.Select(m =>
            {
                var bomConsumption = bomByItem.TryGetValue(m.ItemCode, out var b) ? b : 0m;
                var totalQtyBom = bomConsumption * m.OrderQty;
                (decimal Qty, decimal Used, decimal Balance) actual =
                    actualByItem.TryGetValue(m.ItemCode, out var a) ? a : (0m, 0m, 0m);
                // Same convention as the Roll Reconciliation table:
                // Difference = (Used + Balance) - Actual Qty.
                var difference = (actual.Used + actual.Balance) - actual.Qty;
                // Deviation = Actual Qty vs. what the BOM said was required.
                var deviation = actual.Qty - totalQtyBom;

                return (object)new
                {
                    poNo = buyerPO,
                    itemCode = m.ItemCode,
                    itemDescription = m.ItemName,
                    poQty = m.OrderQty,
                    bomConsumption,
                    markerConsumption = markerCons,
                    totalQtyBom,
                    totalQtyActual = actual.Qty,
                    totalUsedByCutting = actual.Used,
                    balanceInCutting = actual.Balance,
                    difference,
                    deviation
                };
            }).ToList();
        }

        [HttpGet]
        public async Task<IActionResult> GetReconciliationSummary(string mrnNo, string buyerPO)
        {
            if (string.IsNullOrWhiteSpace(mrnNo) || string.IsNullOrWhiteSpace(buyerPO))
                return Json(new { success = false, message = "MRN No and Buyer PO are required." });

            try
            {
                var rows = await BuildReconciliationSummaryAsync(mrnNo, buyerPO);
                return Json(new { success = true, data = rows });
            }
            catch (InvalidOperationException ex)
            {
                return Json(new { success = false, message = ex.Message });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in GetReconciliationSummary for MRN {MrnNo}, PO {BuyerPO}", mrnNo, buyerPO);
                return Json(new { success = false, message = "Error: " + ex.Message });
            }
        }

        [HttpGet]
        public async Task<IActionResult> ExportReconciliationSummary(string mrnNo, string buyerPO)
        {
            if (string.IsNullOrWhiteSpace(mrnNo) || string.IsNullOrWhiteSpace(buyerPO))
                return BadRequest("MRN No and Buyer PO are required.");

            List<object> rows;
            try
            {
                rows = await BuildReconciliationSummaryAsync(mrnNo, buyerPO);
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(ex.Message);
            }

            ExcelPackage.LicenseContext = LicenseContext.NonCommercial;
            using var package = new ExcelPackage();
            var ws = package.Workbook.Worksheets.Add("Reconciliation Summary");

            var headers = new[]
            {
                "PO No", "Item Code", "Item Description", "PO Qty", "BOM Consumption", "Marker Cons.",
                "Total Qty (BOM)", "Total Qty (Actual)", "Total Used by Cutting", "Balance In Cutting",
                "Difference (+/-)", "Deviation"
            };
            for (int c = 0; c < headers.Length; c++) ws.Cells[1, c + 1].Value = headers[c];
            using (var range = ws.Cells[1, 1, 1, headers.Length])
            {
                range.Style.Font.Bold = true;
                range.Style.Fill.PatternType = OfficeOpenXml.Style.ExcelFillStyle.Solid;
                range.Style.Fill.BackgroundColor.SetColor(System.Drawing.Color.LightGray);
            }

            int row = 2;
            foreach (dynamic r in rows)
            {
                ws.Cells[row, 1].Value = r.poNo;
                ws.Cells[row, 2].Value = r.itemCode;
                ws.Cells[row, 3].Value = r.itemDescription;
                ws.Cells[row, 4].Value = r.poQty;
                ws.Cells[row, 5].Value = r.bomConsumption;
                ws.Cells[row, 6].Value = r.markerConsumption;
                ws.Cells[row, 7].Value = r.totalQtyBom;
                ws.Cells[row, 8].Value = r.totalQtyActual;
                ws.Cells[row, 9].Value = r.totalUsedByCutting;
                ws.Cells[row, 10].Value = r.balanceInCutting;
                ws.Cells[row, 11].Value = r.difference;
                ws.Cells[row, 12].Value = r.deviation;
                row++;
            }
            ws.Cells[1, 1, row - 1, headers.Length].AutoFitColumns();

            var stream = new MemoryStream();
            package.SaveAs(stream);
            stream.Position = 0;
            var fileName = $"ReconciliationSummary_{mrnNo}_{buyerPO}_{DateTime.Now:yyyyMMdd_HHmmss}.xlsx";
            return File(stream, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fileName);
        }

        // ================================================================
        // Helpers
        // ================================================================
        private class BomRow
        {
            public string ItemCode { get; set; }
            public string ItemName { get; set; }
            public string UOM { get; set; }
            public decimal RequiredQty { get; set; }
        }

        private async Task<List<BomRow>> RawQueryBOMItems(string style)
        {
            var list = new List<BomRow>();
            var conn = _context.Database.GetDbConnection();
            await conn.OpenAsync();
            try
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT ItemCode, ItemName, UOM, RequiredQty FROM dbo.FabricBOMItems WHERE Style = @Style ORDER BY ItemCode;";
                AddParam(cmd, "@Style", style);
                using var rd = await cmd.ExecuteReaderAsync();
                while (await rd.ReadAsync())
                {
                    list.Add(new BomRow
                    {
                        ItemCode = rd.GetString(0),
                        ItemName = rd.IsDBNull(1) ? null : rd.GetString(1),
                        UOM = rd.IsDBNull(2) ? null : rd.GetString(2),
                        RequiredQty = rd.GetDecimal(3)
                    });
                }
            }
            finally
            {
                await conn.CloseAsync();
            }
            return list;
        }

        private static void AddParam(IDbCommand cmd, string name, object value)
        {
            var p = cmd.CreateParameter();
            p.ParameterName = name;
            p.Value = value ?? DBNull.Value;
            cmd.Parameters.Add(p);
        }
    }
}
