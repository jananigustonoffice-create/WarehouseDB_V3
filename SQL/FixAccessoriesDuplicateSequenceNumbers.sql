/* ============================================================================
   Accessories R-Number / Sequence No duplicate cleanup
   ----------------------------------------------------------------------------
   Run this ONCE against the live database before (or right after) deploying the
   duplicate-prevention fix. The application creates the UNIQUE index
   UX_AccessoriesDetails_SequenceNumber automatically on startup, but ONLY when
   no duplicates exist. Use this script to find and clear them first.

   Nothing here changes data until you uncomment STEP 3.
   Always take a backup first.
   ============================================================================ */

-- ---------------------------------------------------------------------------
-- STEP 1 - Which sequence numbers are duplicated, and how many copies
-- ---------------------------------------------------------------------------
SELECT  d.SequenceNumber,
        COUNT(*) AS Copies
FROM    dbo.AccessoriesDetails d
WHERE   d.SequenceNumber IS NOT NULL
  AND   d.SequenceNumber <> ''
GROUP BY d.SequenceNumber
HAVING  COUNT(*) > 1
ORDER BY Copies DESC, d.SequenceNumber;


-- ---------------------------------------------------------------------------
-- STEP 2 - Full context for every duplicated row so you can decide which copy
--          is the "real" one. Look at: which invoice, when created, and whether
--          the row has already been given a location or issued (LocationRefNo /
--          IssuQty). A row that is still unplaced and un-issued is safe to
--          renumber; one that is already on a shelf or issued is a business
--          decision - the physical label is already printed.
-- ---------------------------------------------------------------------------
SELECT  d.Id,
        d.SequenceNumber,
        d.HeaderId,
        h.InvoiceNumber,
        h.InvoiceDate,
        h.FactoryCode,
        h.CreatedOn          AS HeaderCreatedOn,
        d.ItemCode,
        d.Qty,
        d.UOM,
        d.LocationRefNo,
        d.UpdateQty,
        d.IssuQty,
        d.LastUpdated
FROM    dbo.AccessoriesDetails d
JOIN    dbo.AccessoriesHeaders h ON h.Id = d.HeaderId
WHERE   d.SequenceNumber IN (
            SELECT SequenceNumber
            FROM   dbo.AccessoriesDetails
            WHERE  SequenceNumber IS NOT NULL AND SequenceNumber <> ''
            GROUP BY SequenceNumber
            HAVING COUNT(*) > 1
        )
ORDER BY d.SequenceNumber, d.Id;


/* ---------------------------------------------------------------------------
   STEP 3 - Renumber the *newer* copy of each duplicate to a fresh number above
            the current maximum for that factory.

   ONLY safe for rows that are NOT yet located and NOT yet issued
   (LocationRefNo IS NULL AND (IssuQty IS NULL OR IssuQty IN ('','0'))).
   For rows that are already located/issued, stop and handle them manually with
   the stores team - a printed label is involved.

   Review STEP 2 output first, then uncomment and run inside a transaction.
   --------------------------------------------------------------------------- */
/*
BEGIN TRAN;

;WITH dups AS (
    SELECT  d.Id,
            d.SequenceNumber,
            h.FactoryCode,
            ROW_NUMBER() OVER (PARTITION BY d.SequenceNumber ORDER BY d.Id) AS rn
    FROM    dbo.AccessoriesDetails d
    JOIN    dbo.AccessoriesHeaders h ON h.Id = d.HeaderId
    WHERE   d.SequenceNumber IN (
                SELECT SequenceNumber
                FROM   dbo.AccessoriesDetails
                WHERE  SequenceNumber IS NOT NULL AND SequenceNumber <> ''
                GROUP BY SequenceNumber
                HAVING COUNT(*) > 1)
),
maxnum AS (
    SELECT  h.FactoryCode,
            MAX(TRY_CONVERT(bigint,
                SUBSTRING(d.SequenceNumber, LEN('ACC' + h.FactoryCode) + 1, 50))) AS MaxNum
    FROM    dbo.AccessoriesDetails d
    JOIN    dbo.AccessoriesHeaders h ON h.Id = d.HeaderId
    WHERE   d.SequenceNumber LIKE 'ACC' + h.FactoryCode + '%'
      AND   SUBSTRING(d.SequenceNumber, LEN('ACC' + h.FactoryCode) + 1, 50) NOT LIKE '%[^0-9]%'
    GROUP BY h.FactoryCode
)
UPDATE  d
SET     d.SequenceNumber =
            'ACC' + dups.FactoryCode +
            RIGHT('0000000' + CAST(
                maxnum.MaxNum
                + ROW_NUMBER() OVER (PARTITION BY dups.FactoryCode ORDER BY dups.Id)
                AS varchar(20)), 7),
        d.LastUpdated = GETDATE(),
        d.ModifiedBy  = 'DUP-FIX'
FROM    dbo.AccessoriesDetails d
JOIN    dups   ON dups.Id = d.Id AND dups.rn > 1          -- keep the first, renumber the rest
JOIN    maxnum ON maxnum.FactoryCode = dups.FactoryCode
WHERE   d.LocationRefNo IS NULL
  AND   (d.IssuQty IS NULL OR d.IssuQty IN ('', '0'));

-- Re-check: should return no rows
SELECT SequenceNumber, COUNT(*)
FROM   dbo.AccessoriesDetails
WHERE  SequenceNumber IS NOT NULL AND SequenceNumber <> ''
GROUP BY SequenceNumber
HAVING COUNT(*) > 1;

-- COMMIT;   -- or ROLLBACK;
*/


-- ---------------------------------------------------------------------------
-- STEP 4 - After STEP 1 returns nothing, restart the application. It will
--          create UX_AccessoriesDetails_SequenceNumber on startup. To create it
--          by hand instead:
-- ---------------------------------------------------------------------------
/*
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'UX_AccessoriesDetails_SequenceNumber')
    CREATE UNIQUE INDEX UX_AccessoriesDetails_SequenceNumber
    ON dbo.AccessoriesDetails (SequenceNumber)
    WHERE SequenceNumber IS NOT NULL AND SequenceNumber <> '';
*/
