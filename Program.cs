using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;
using StoresManagementSystem.Data;
using StoresManagementSystem.Services;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
builder.Services.AddDbContext<StoresDbContext>(options =>
    options.UseSqlServer(builder.Configuration.GetConnectionString("DefaultConnection")));

// ✅ ADD distributed cache for session support
builder.Services.AddDistributedMemoryCache();
// ✅ ADD THESE TWO LINES
builder.Services.AddMemoryCache();
builder.Services.AddScoped<IPermissionService, PermissionService>();


// ✅ ADD session service
builder.Services.AddSession(options =>
{
    // Matches the auth cookie's lifetime below - HomeController.Index()
    // compares the auth cookie's SessionId claim against this session's
    // AuthSessionId and force-logs-out on a mismatch, so if this timeout is
    // shorter than the auth cookie's, users get logged out on the next idle
    // period even though their login should still be valid.
    options.IdleTimeout = TimeSpan.FromDays(2);
    options.Cookie.HttpOnly = true;
    options.Cookie.IsEssential = true;
    options.Cookie.Name = "StoresMS.Session";
});

builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.LoginPath = "/Login/Index";
        options.LogoutPath = "/Login/Logout";
        options.AccessDeniedPath = "/Login/Index";

        // Login stays valid for 2 days (matches Session.IdleTimeout above and
        // LoginController's RememberMe expiry) so users aren't logged out
        // after every 30 minutes of inactivity.
        options.ExpireTimeSpan = TimeSpan.FromDays(2);

        options.SlidingExpiration = true;   // Resets timer on each request
        options.Cookie.HttpOnly = true;
        options.Cookie.Name = "StoresMS.Auth";
    });

builder.Services.AddControllersWithViews(options =>
{
    options.Filters.Add<StoresManagementSystem.Filters.ForcePasswordChangeFilter>();
});

var app = builder.Build();

// Ensure AccessoriesDetails.NoCount exists before any request queries that
// table - EF's AccessoriesDetail model includes it, so every query against
// AccessoriesDetails (not just the split endpoints) needs the column present.
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<StoresDbContext>();
    db.Database.ExecuteSqlRaw(@"
        IF COL_LENGTH('dbo.AccessoriesDetails', 'NoCount') IS NULL
        BEGIN
            ALTER TABLE dbo.AccessoriesDetails ADD NoCount INT NOT NULL DEFAULT 0;
        END;");

    // Same reasoning for InvoiceItemDetails.Printed/PrintedOn/PrintedBy - EF's
    // InvoiceItem model includes them (Split History print tracking), so every
    // query against InvoiceItemDetails (e.g. Item Master's quantity rollup)
    // needs them present, not just the split/print endpoints.
    db.Database.ExecuteSqlRaw(@"
        IF COL_LENGTH('dbo.InvoiceItemDetails', 'Printed') IS NULL
        BEGIN
            ALTER TABLE dbo.InvoiceItemDetails ADD Printed BIT NOT NULL DEFAULT 0;
        END;
        IF COL_LENGTH('dbo.InvoiceItemDetails', 'PrintedOn') IS NULL
        BEGIN
            ALTER TABLE dbo.InvoiceItemDetails ADD PrintedOn DATETIME NULL;
        END;
        IF COL_LENGTH('dbo.InvoiceItemDetails', 'PrintedBy') IS NULL
        BEGIN
            ALTER TABLE dbo.InvoiceItemDetails ADD PrintedBy NVARCHAR(100) NULL;
        END;");

    // MRNDetails.ItemName / Quality hold fabric composition text (e.g. "44% MODACRYLIC,
    // 30% COTTON, ...") that overflowed the original NVARCHAR(100) at Create MRN.
    // Growing an NVARCHAR is metadata-only, so the < check keeps this cheap on re-runs.
    db.Database.ExecuteSqlRaw(@"
        IF COL_LENGTH('dbo.MRNDetails', 'ItemName') BETWEEN 1 AND 1999
            ALTER TABLE dbo.MRNDetails ALTER COLUMN ItemName NVARCHAR(1000) NULL;
        IF COL_LENGTH('dbo.MRNDetails', 'Quality') BETWEEN 1 AND 1999
            ALTER TABLE dbo.MRNDetails ALTER COLUMN Quality NVARCHAR(1000) NULL;");

    // Plani8 order template columns kept on the PO master (Requisition > Upload PO).
    db.Database.ExecuteSqlRaw(@"
        IF OBJECT_ID('dbo.POMasters', 'U') IS NOT NULL
        BEGIN
        IF COL_LENGTH('dbo.POMasters', 'TypeOfOrder') IS NULL ALTER TABLE dbo.POMasters ADD TypeOfOrder NVARCHAR(100) NULL;
        IF COL_LENGTH('dbo.POMasters', 'Season') IS NULL ALTER TABLE dbo.POMasters ADD Season NVARCHAR(100) NULL;
        IF COL_LENGTH('dbo.POMasters', 'ProductType') IS NULL ALTER TABLE dbo.POMasters ADD ProductType NVARCHAR(100) NULL;
        IF COL_LENGTH('dbo.POMasters', 'SMV') IS NULL ALTER TABLE dbo.POMasters ADD SMV DECIMAL(18,4) NULL;
        IF COL_LENGTH('dbo.POMasters', 'OCSNo') IS NULL ALTER TABLE dbo.POMasters ADD OCSNo NVARCHAR(100) NULL;
        IF COL_LENGTH('dbo.POMasters', 'TolerancePercent') IS NULL ALTER TABLE dbo.POMasters ADD TolerancePercent DECIMAL(18,4) NULL;
        IF COL_LENGTH('dbo.POMasters', 'ShipmentMode') IS NULL ALTER TABLE dbo.POMasters ADD ShipmentMode NVARCHAR(100) NULL;
        IF COL_LENGTH('dbo.POMasters', 'Destination') IS NULL ALTER TABLE dbo.POMasters ADD Destination NVARCHAR(200) NULL;
        IF COL_LENGTH('dbo.POMasters', 'OrderDate') IS NULL ALTER TABLE dbo.POMasters ADD OrderDate DATETIME NULL;
        END;");

    // Paused work (DraftController) - Issuing / Split screens let the user
    // Pause what is on screen (scanned rolls, entries ...) and Resume it later,
    // e.g. after lunch. The screen state is stored as JSON per user + screen.
    db.Database.ExecuteSqlRaw(@"
        IF OBJECT_ID('dbo.ScreenDrafts', 'U') IS NULL
        BEGIN
            CREATE TABLE dbo.ScreenDrafts (
                Id INT IDENTITY(1,1) PRIMARY KEY,
                UserName NVARCHAR(100) NOT NULL,
                ScreenKey NVARCHAR(50) NOT NULL,
                Title NVARCHAR(200) NULL,
                Payload NVARCHAR(MAX) NOT NULL,
                PausedOn DATETIME NOT NULL);
            CREATE INDEX IX_ScreenDrafts_User ON dbo.ScreenDrafts (UserName, ScreenKey);
        END;");

    // Stock Taking (StockTakingController) - one row per count session, a log
    // of every Start/Pause/Resume/Complete, and every counted line (scanned
    // or manually entered; manual lines wait in "Temp" until confirmed).
    db.Database.ExecuteSqlRaw(@"
        IF OBJECT_ID('dbo.StockTakeSessions', 'U') IS NULL
        BEGIN
            CREATE TABLE dbo.StockTakeSessions (
                Id INT IDENTITY(1,1) PRIMARY KEY,
                StockTakeNo NVARCHAR(30) NOT NULL,
                MaterialType NVARCHAR(20) NOT NULL,
                FactoryCode NVARCHAR(50) NOT NULL,
                Remarks NVARCHAR(500) NULL,
                Status NVARCHAR(20) NOT NULL,
                StartedOn DATETIME NOT NULL,
                StartedBy NVARCHAR(100) NULL,
                CompletedOn DATETIME NULL,
                CompletedBy NVARCHAR(100) NULL,
                LastActionOn DATETIME NOT NULL);
            CREATE UNIQUE INDEX UX_StockTakeSessions_No ON dbo.StockTakeSessions (StockTakeNo);
        END;
        IF OBJECT_ID('dbo.StockTakeSessionLog', 'U') IS NULL
        BEGIN
            CREATE TABLE dbo.StockTakeSessionLog (
                Id INT IDENTITY(1,1) PRIMARY KEY,
                SessionId INT NOT NULL,
                Action NVARCHAR(20) NOT NULL,
                ActionOn DATETIME NOT NULL,
                ActionBy NVARCHAR(100) NULL,
                Note NVARCHAR(500) NULL);
            CREATE INDEX IX_StockTakeSessionLog_Session ON dbo.StockTakeSessionLog (SessionId);
        END;
        IF OBJECT_ID('dbo.StockTakeEntries', 'U') IS NULL
        BEGIN
            CREATE TABLE dbo.StockTakeEntries (
                Id INT IDENTITY(1,1) PRIMARY KEY,
                SessionId INT NOT NULL,
                Barcode NVARCHAR(100) NULL,
                EntryMode NVARCHAR(10) NOT NULL,
                EntryStatus NVARCHAR(10) NOT NULL,
                ItemCode NVARCHAR(100) NULL,
                ItemName NVARCHAR(500) NULL,
                UOM NVARCHAR(50) NULL,
                LocationRefNo NVARCHAR(50) NULL,
                SystemQty DECIMAL(18,2) NULL,
                CountedQty DECIMAL(18,2) NOT NULL,
                InSystem BIT NOT NULL DEFAULT 0,
                Remarks NVARCHAR(500) NULL,
                CreatedOn DATETIME NOT NULL,
                CreatedBy NVARCHAR(100) NULL,
                ConfirmedOn DATETIME NULL,
                ConfirmedBy NVARCHAR(100) NULL);
            CREATE INDEX IX_StockTakeEntries_Session ON dbo.StockTakeEntries (SessionId, Barcode);
        END;
        IF OBJECT_ID('dbo.StockTakeSystemSnapshot', 'U') IS NULL
        BEGIN
            -- System balance frozen at Complete, so a finished stock take's
            -- variance report doesn't drift as stock keeps moving afterwards.
            CREATE TABLE dbo.StockTakeSystemSnapshot (
                Id INT IDENTITY(1,1) PRIMARY KEY,
                SessionId INT NOT NULL,
                Barcode NVARCHAR(100) NULL,
                ItemCode NVARCHAR(100) NULL,
                ItemName NVARCHAR(500) NULL,
                UOM NVARCHAR(50) NULL,
                LocationRefNo NVARCHAR(50) NULL,
                Balance DECIMAL(18,2) NOT NULL);
            CREATE INDEX IX_StockTakeSystemSnapshot_Session ON dbo.StockTakeSystemSnapshot (SessionId);
        END;
        -- The Temporary list / confirm step was removed - typed (Manual)
        -- entries now count straight away, so move any left waiting into the count.
        UPDATE dbo.StockTakeEntries
        SET EntryStatus = 'Confirmed', ConfirmedOn = ISNULL(ConfirmedOn, CreatedOn), ConfirmedBy = ISNULL(ConfirmedBy, CreatedBy)
        WHERE EntryStatus = 'Temp';");

    // Accessories Return (AccessoriesReturnController) - returned stock by Item
    // Code (no barcode). Created here, not on first use, because Inventory
    // Status and Item Master read it on every load.
    db.Database.ExecuteSqlRaw(@"
        IF OBJECT_ID('dbo.AccessoriesReturns', 'U') IS NULL
        BEGIN
            CREATE TABLE dbo.AccessoriesReturns (
                Id INT IDENTITY(1,1) PRIMARY KEY,
                ReturnNo NVARCHAR(30) NOT NULL,
                ReturnType NVARCHAR(10) NOT NULL,
                FactoryCode NVARCHAR(50) NOT NULL,
                FromFactoryCode NVARCHAR(50) NULL,
                ItemCode NVARCHAR(100) NOT NULL,
                ItemName NVARCHAR(500) NULL,
                UOM NVARCHAR(50) NULL,
                ReturnQty DECIMAL(18,2) NOT NULL,
                Remarks NVARCHAR(500) NULL,
                ReturnedBy NVARCHAR(100) NULL,
                ReturnedOn DATETIME NOT NULL);
            CREATE INDEX IX_AccessoriesReturns_Item ON dbo.AccessoriesReturns (ItemCode, FactoryCode);
            CREATE INDEX IX_AccessoriesReturns_No ON dbo.AccessoriesReturns (ReturnNo);
        END;
        -- Barcode Mismatch (Issuing > Accessories) only overwrote UpdateQty, so a
        -- Short(-) left no trace. Every correction is logged here from now on,
        -- for the Barcodewise Log screen.
        IF OBJECT_ID('dbo.AccessoriesQtyAdjustLog', 'U') IS NULL
        BEGIN
            CREATE TABLE dbo.AccessoriesQtyAdjustLog (
                Id INT IDENTITY(1,1) PRIMARY KEY,
                RNumber NVARCHAR(50) NOT NULL,
                ItemCode NVARCHAR(100) NULL,
                OldQty DECIMAL(18,2) NOT NULL,
                ExcessQty DECIMAL(18,2) NOT NULL,
                ShortQty DECIMAL(18,2) NOT NULL,
                NewQty DECIMAL(18,2) NOT NULL,
                ExcessRNumber NVARCHAR(50) NULL,
                AdjustedBy NVARCHAR(100) NULL,
                AdjustedOn DATETIME NOT NULL);
            CREATE INDEX IX_AccessoriesQtyAdjustLog_RNumber ON dbo.AccessoriesQtyAdjustLog (RNumber);
        END;
        -- Inter Factory returns record the scanned barcode.
        IF COL_LENGTH('dbo.AccessoriesReturns', 'RefNo') IS NULL
        BEGIN
            ALTER TABLE dbo.AccessoriesReturns ADD RefNo NVARCHAR(50) NULL;
        END;");

    // Same Factory returns are now always against a barcode (RefNo). A return
    // that gets its own new printable barcode stores it in ReturnBarcode (the
    // new AccessoriesDetails row carries the stock, so those returns are NOT
    // added again to the RefNo / item balances). Separate batch so the new
    // columns exist before anything references them.
    db.Database.ExecuteSqlRaw(@"
        IF COL_LENGTH('dbo.AccessoriesReturns', 'ReturnBarcode') IS NULL
            ALTER TABLE dbo.AccessoriesReturns ADD ReturnBarcode NVARCHAR(50) NULL;
        IF COL_LENGTH('dbo.AccessoriesReturns', 'Printed') IS NULL
            ALTER TABLE dbo.AccessoriesReturns ADD Printed BIT NOT NULL CONSTRAINT DF_AccessoriesReturns_Printed DEFAULT 0;
        IF COL_LENGTH('dbo.AccessoriesReturns', 'PrintedOn') IS NULL
            ALTER TABLE dbo.AccessoriesReturns ADD PrintedOn DATETIME NULL;
        IF COL_LENGTH('dbo.AccessoriesReturns', 'PrintedBy') IS NULL
            ALTER TABLE dbo.AccessoriesReturns ADD PrintedBy NVARCHAR(100) NULL;
        IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_AccessoriesReturns_RefNo' AND object_id = OBJECT_ID('dbo.AccessoriesReturns'))
            CREATE INDEX IX_AccessoriesReturns_RefNo ON dbo.AccessoriesReturns (RefNo);");

    // Screen Privileges: register screens added after the original 32 so they
    // show in the privilege matrix, and give every Manager / IT role full
    // rights on them - the same default the existing screens have (those roles
    // are also "super roles" in PermissionService). Only inserts what's
    // missing, so it never overwrites privileges someone has changed.
    db.Database.ExecuteSqlRaw(@"
        DECLARE @New TABLE (ScreenCode NVARCHAR(50), ScreenName NVARCHAR(100), ModuleName NVARCHAR(50),
                            ControllerName NVARCHAR(100), DisplayOrder INT);
        INSERT INTO @New VALUES
            ('BOM',                'BOM',                         'Module Management', 'Reconciliation',             320),
            ('RECONCILIATION',     'Reconciliation (Fabric)',     'Module Management', 'Reconciliation',             330),
            ('ACC_RECONCILIATION', 'Reconciliation (Accessories)','Module Management', 'AccessoriesReconciliation',  340),
            ('SPLIT',              'Split (Fabric)',              'Module Management', 'Issuing',                    350),
            ('ACC_SPLIT',          'Split (Accessories)',         'Module Management', 'Issuing',                    360),
            ('STOCK_TAKING',       'Stock Taking (Fabric)',       'Module Management', 'StockTaking',                370),
            ('ACC_STOCK_TAKING',   'Stock Taking (Accessories)',  'Module Management', 'StockTaking',                380),
            ('ACC_RETURN',         'Return (Accessories)',        'Module Management', 'AccessoriesReturn',          390),
            ('RPT_ACC_INVENTORY',  'Inventory Status (Acc)',      'Reports',           'AccessoriesInventoryStatus', 435),
            ('RPT_LOC_SCAN',       'Location Scan',               'Reports',           'LocationScan',               480),
            ('RPT_ACC_LOC_SCAN',   'Location Scan (Acc)',         'Reports',           'AccessoriesLocationScan',    490),
            ('RPT_AI_DECISION',    'AI Based Decision',           'Reports',           'AIDecision',                 500),
            ('RPT_ITEM_LOGS',      'Itemwise Logs',               'Reports',           'TransactionLog',             510),
            ('RPT_BARCODE_LOGS',   'Barcodewise Log',             'Reports',           'BarcodeLog',                 520);

        INSERT INTO dbo.Screens (ScreenCode, ScreenName, ModuleName, ControllerName, DisplayOrder, IsActive)
        SELECT n.ScreenCode, n.ScreenName, n.ModuleName, n.ControllerName, n.DisplayOrder, 1
        FROM @New n
        WHERE NOT EXISTS (SELECT 1 FROM dbo.Screens s WHERE s.ScreenCode = n.ScreenCode);

        INSERT INTO dbo.RoleScreenPermissions (RoleId, ScreenId, CanView, CanAdd, CanEdit, CanDelete, UpdatedBy, UpdatedDate)
        SELECT r.RoleId, s.ScreenId, 1, 1, 1, 1, 'System', GETDATE()
        FROM dbo.Screens s
        INNER JOIN @New n ON n.ScreenCode = s.ScreenCode
        CROSS JOIN dbo.Roles r
        WHERE r.IsActive = 1
          AND (r.RoleCode = 'IT' OR r.RoleName LIKE '%Manager%' OR r.RoleName LIKE '%IT%')
          AND NOT EXISTS (SELECT 1 FROM dbo.RoleScreenPermissions p WHERE p.RoleId = r.RoleId AND p.ScreenId = s.ScreenId);");

    // AccessoriesDetails.SequenceNumber (the R-Number / barcode) must be globally
    // unique - a duplicate is a critical data-integrity fault. Create a filtered
    // UNIQUE index, but ONLY if the current data has no duplicates. If duplicates
    // exist the index is skipped (app still starts) and an error is logged -
    // operators must clean the duplicates up (see
    // SQL/FixAccessoriesDuplicateSequenceNumbers.sql) and restart.
    var accSeqIndexState = db.Database.SqlQueryRaw<string>(
        "SELECT CAST(CASE " +
        "  WHEN EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'UX_AccessoriesDetails_SequenceNumber') THEN 'exists' " +
        "  WHEN EXISTS (SELECT 1 FROM dbo.AccessoriesDetails WHERE SequenceNumber IS NOT NULL AND SequenceNumber <> '' " +
        "              GROUP BY SequenceNumber HAVING COUNT(*) > 1) THEN 'duplicates' " +
        "  ELSE 'clean' END AS nvarchar(20)) AS [Value]")
        .AsEnumerable().FirstOrDefault();

    var accSeqLog = scope.ServiceProvider.GetRequiredService<ILoggerFactory>()
        .CreateLogger("Startup.AccessoriesSequenceIndex");

    if (accSeqIndexState == "clean")
    {
        db.Database.ExecuteSqlRaw(
            "CREATE UNIQUE INDEX UX_AccessoriesDetails_SequenceNumber " +
            "ON dbo.AccessoriesDetails (SequenceNumber) " +
            "WHERE SequenceNumber IS NOT NULL AND SequenceNumber <> '';");
        accSeqLog.LogInformation("Created UNIQUE index UX_AccessoriesDetails_SequenceNumber.");
    }
    else if (accSeqIndexState == "duplicates")
    {
        accSeqLog.LogError(
            "dbo.AccessoriesDetails has DUPLICATE SequenceNumber values. The UNIQUE index " +
            "UX_AccessoriesDetails_SequenceNumber was NOT created. Clean up the duplicates " +
            "(SQL/FixAccessoriesDuplicateSequenceNumbers.sql) and restart so the guard is enforced.");
    }
}

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");
    app.UseHsts();
}

app.UseHttpsRedirection();
app.UseStaticFiles();
app.UseRouting();

// ✅ Order matters: Session → Auth → AuthZ
app.UseSession();           
app.UseAuthentication();
app.UseAuthorization();

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Login}/{action=Index}/{id?}");

app.Run();