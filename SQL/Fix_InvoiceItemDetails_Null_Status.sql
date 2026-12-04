-- Rolls whose Status was overwritten with NULL by a quantity-only save on the Inspection
-- screen (e.g. TestFab002 lot 2, CAL0000020). Review the list first, then run the UPDATE.
SELECT InvoiceItemID, SequenceNumber, Status, LocationRefNo, UpdatedAt, ModifiedBy
FROM InvoiceItemDetails
WHERE Status IS NULL;

-- A roll with a location was stored before it was inspected, so put it back to 'Stored'
-- (it can then be inspected again on the Inspection screen). Rolls with no location go
-- back to 'Pending'.
-- UPDATE InvoiceItemDetails
-- SET Status = CASE WHEN ISNULL(LocationRefNo, '') <> '' THEN 'Stored' ELSE 'Pending' END
-- WHERE Status IS NULL;
