/*
  Re-enters the Accessories Issue (INTER FACTORY tab) that was lost when the screen crashed.
  Does exactly what the screen's Confirm does (AccessoriesIssuingRepository.SaveIssue):
    1 AccessoriesIssuingHeaders row (IssueType InterFactory, IssueNumber TRF-nnnnnn), 1 AccessoriesIssuingPOStyles row,
    1 AccessoriesIssuingDetails row per Ref No, and AccessoriesDetails.IssuQty += issue qty.
  Every line is re-checked against live stock first; if anything fails the whole thing rolls back.

  BEFORE RUNNING - fill in the 3 values under "SETTINGS" (To Factory, Login name, Date).
  It runs in PREVIEW mode (@Commit = 0): it shows the lines and then ROLLS BACK.
  Check the output, then set @Commit = 1 and run again to save.
  Run it ONCE only - running it twice would issue the quantities twice.

  NOTE: the pasted list was cut off in the middle of the last row (ACCCAL0002521),
  and there may be more rows after it. Add the missing rows at the marked place.
*/
SET NOCOUNT ON;
SET XACT_ABORT ON;

-- ============================== SETTINGS ==============================
DECLARE @Commit    BIT           = 0;                 -- 0 = preview only, 1 = save
DECLARE @ToFactory NVARCHAR(50)  = N'<<ENTER TO FACTORY CODE>>';   -- the factory the items were sent TO
DECLARE @CreatedBy NVARCHAR(100) = N'<<ENTER LOGIN USER NAME>>';
DECLARE @IssueDate DATE          = CAST(GETDATE() AS DATE);   -- change if the issue was for another day
DECLARE @MRNNumber NVARCHAR(100) = N'0';   -- Inter Factory has no MRN; the screen sends 0
-- ======================================================================

DECLARE @Factory NVARCHAR(50)  = N'GLL';
DECLARE @PO      NVARCHAR(200) = N'360869,361578';
DECLARE @Style   NVARCHAR(100) = N'1694';

IF @ToFactory LIKE N'<<%' OR @CreatedBy LIKE N'<<%'
BEGIN RAISERROR('Fill in @ToFactory and @CreatedBy first.', 16, 1); RETURN; END;

CREATE TABLE #Lines (RNumber NVARCHAR(100) PRIMARY KEY, IssueQty DECIMAL(18,2) NOT NULL);
INSERT INTO #Lines (RNumber, IssueQty) VALUES
 (N'ACCCAL0002463', 65),  (N'ACCCAL0002495', 46),  (N'ACCCAL0002456', 40),  (N'ACCCAL0002466', 95),
 (N'ACCCAL0002489', 50),  (N'ACCCAL0002480', 100), (N'ACCCAL0002458', 25),  (N'ACCCAL0002486', 50),
 (N'ACCCAL0002481', 90),  (N'ACCCAL0002483', 51),  (N'ACCCAL0002469', 200), (N'ACCCAL0002465', 200),
 (N'ACCCAL0002490', 39),  (N'ACCCAL0002457', 100), (N'ACCCAL0002476', 112), (N'ACCCAL0002468', 200),
 (N'ACCCAL0002474', 66),  (N'ACCCAL0002484', 100), (N'ACCCAL0002470', 129), (N'ACCCAL0002477', 200),
 (N'ACCCAL0002464', 186), (N'ACCCAL0002460', 100), (N'ACCCAL0002478', 100), (N'ACCCAL0002485', 100),
 (N'ACCCAL0002532', 100), (N'ACCCAL0002524', 180), (N'ACCCAL0002522', 200), (N'ACCCAL0002511', 80),
 (N'ACCCAL0002514', 200), (N'ACCCAL0002542', 50),  (N'ACCCAL0002517', 100), (N'ACCCAL0002513', 20),
 (N'ACCCAL0002535', 100), (N'ACCCAL0002531', 100), (N'ACCCAL0002505', 85),  (N'ACCCAL0002529', 100),
 (N'ACCCAL0002527', 100), (N'ACCCAL0002509', 80),  (N'ACCCAL0002548', 34),  (N'ACCCAL0002536', 100),
 (N'ACCCAL0002534', 82),  (N'ACCCAL0002537', 100), (N'ACCCAL0002525', 100), (N'ACCCAL0002516', 200),
 (N'ACCCAL0002541', 39),  (N'ACCCAL0002528', 150), (N'ACCCAL0002507', 100);
 -- >>> MISSING: the paste ended at "ACCCAL0002521" (R47138900W3...). Add it and any rows after it, e.g.
 -- INSERT INTO #Lines (RNumber, IssueQty) VALUES (N'ACCCAL0002521', <issue qty>);

-- Source stock line for each Ref No (same lookup as the screen: latest row for the SequenceNumber)
SELECT l.RNumber, l.IssueQty,
       d.Id AS SourceDetailId, d.ItemCode, d.ItemName, d.UOM, d.ColorId, c.ColorName, d.SizeId, s.SizeCode,
       d.Qty,
       TRY_CONVERT(DECIMAL(18,2), d.UpdateQty)                     AS UpdateQty,
       ISNULL(TRY_CONVERT(DECIMAL(18,2), d.IssuQty), 0)             AS IssuedSoFar,
       CASE WHEN ISNULL(d.NoCount,0) > 0 THEN 1 ELSE 0 END          AS IsSplitParent
INTO #Src
FROM #Lines l
OUTER APPLY (SELECT TOP 1 * FROM AccessoriesDetails x WHERE x.SequenceNumber = l.RNumber ORDER BY x.Id DESC) d
LEFT JOIN ColorMasters c ON c.ColorId = d.ColorId
LEFT JOIN SizeMasters  s ON s.SizeID  = d.SizeId;

-- Available = UpdateQty (if > 0, or split parent) else Qty; remaining = available - already issued
SELECT *, CASE WHEN UpdateQty IS NOT NULL AND (UpdateQty > 0 OR IsSplitParent = 1) THEN UpdateQty ELSE Qty END AS Available
INTO #Chk FROM #Src;

SELECT RNumber, ItemCode, SizeCode, Qty, UpdateQty, IssuedSoFar, Available,
       Available - IssuedSoFar AS RemainingBefore, IssueQty,
       CASE WHEN SourceDetailId IS NULL THEN 'Ref No NOT FOUND'
            WHEN IssueQty > Available - IssuedSoFar THEN 'EXCEEDS STOCK' ELSE 'ok' END AS Status
FROM #Chk ORDER BY RNumber;

IF EXISTS (SELECT 1 FROM #Chk WHERE SourceDetailId IS NULL OR IssueQty > Available - IssuedSoFar)
BEGIN
    RAISERROR('Some lines are not found or exceed stock (see Status above). Nothing was saved.', 16, 1);
    RETURN;
END;

BEGIN TRAN;

DECLARE @HeaderId INT;
INSERT INTO AccessoriesIssuingHeaders
    (IssueType, FactoryCode, ToFactoryCode, MRNNumber, LineNumber, PONumber, Style, MRColour, NoOfPackages, IssueDate, CreatedBy, CreatedDate)
VALUES
    (N'InterFactory', @Factory, @ToFactory, @MRNNumber, NULL, @PO, @Style, NULL, NULL, @IssueDate, @CreatedBy, GETDATE());
SET @HeaderId = CAST(SCOPE_IDENTITY() AS INT);

-- Inter Factory issue number, same rule as the screen (TRF- + 6-digit header id)
UPDATE AccessoriesIssuingHeaders SET IssueNumber = N'TRF-' + RIGHT('000000' + CAST(@HeaderId AS VARCHAR(10)), 6) WHERE Id = @HeaderId;

INSERT INTO AccessoriesIssuingPOStyles (HeaderId, PONumber, Style, Colour) VALUES (@HeaderId, @PO, @Style, NULL);

INSERT INTO AccessoriesIssuingDetails
    (HeaderId, SourceDetailId, RNumber, ItemCode, ItemName, UOM, ColorId, ColorName, SizeId, SizeCode, Qty, UpdateQty, IssuQty, Remark)
SELECT @HeaderId, SourceDetailId, RNumber, ItemCode, ItemName, UOM, ColorId, ColorName, SizeId, SizeCode,
       Qty, NULLIF(UpdateQty, 0), IssueQty, NULL
FROM #Chk
ORDER BY RNumber;

UPDATE d
SET d.IssuQty    = CONVERT(NVARCHAR(50), ISNULL(TRY_CONVERT(DECIMAL(18,2), d.IssuQty), 0) + c.IssueQty),
    d.ModifiedBy = @CreatedBy,
    d.LastUpdated = GETDATE()
FROM AccessoriesDetails d
JOIN #Chk c ON c.SourceDetailId = d.Id;

SELECT @HeaderId AS HeaderId, COUNT(*) AS Lines, SUM(IssueQty) AS TotalIssueQty FROM #Chk;

IF @Commit = 1 BEGIN COMMIT TRAN; PRINT 'SAVED. Issue reference #' + CAST(@HeaderId AS VARCHAR(20)) + '  (TRF-' + RIGHT('000000' + CAST(@HeaderId AS VARCHAR(10)), 6) + ')'; END
ELSE            BEGIN ROLLBACK TRAN; PRINT 'PREVIEW ONLY - rolled back. Set @Commit = 1 to save.'; END;

DROP TABLE #Lines, #Src, #Chk;
