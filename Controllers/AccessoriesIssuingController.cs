using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using StoresManagementSystem.Data;
using StoresManagementSystem.Models.AccessoriesIssuing;

namespace StoresManagementSystem.Controllers
{
    [Authorize]
    public class AccessoriesIssuingController : Controller
    {
        private readonly AccessoriesIssuingRepository _repo;

        public AccessoriesIssuingController(IConfiguration config)
        {
            _repo = new AccessoriesIssuingRepository(config);
        }

        public IActionResult Index()
        {
            _repo.EnsureSchema();
            ViewBag.Factories = _repo.GetFactories();
            ViewBag.PurchaseOrders = _repo.GetPurchaseOrders();
            ViewBag.RNumbers = _repo.GetRNumbers();
            ViewBag.UserFactoryCode = User.FindFirst("FactoryCode")?.Value ?? "";
            return View();
        }

        [HttpGet]
        public IActionResult DebugSchema()
        {
            var cols = _repo.GetTableColumnInfo(
                "AccessoriesIssuingHeaders",
                "AccessoriesIssuingDetails",
                "AccessoriesDetails");

            var text = string.Join("\n", cols.Select(c =>
            {
                dynamic d = c;
                string size = d.MaxLength != null ? $"({d.MaxLength})"
                    : d.Precision != null ? $"({d.Precision},{d.Scale})"
                    : "";
                return $"{d.Table}.{d.Column} = {d.Type}{size}";
            }));

            return Content(text, "text/plain");
        }

        [HttpGet]
        public IActionResult GetMRStyles(string po) => Json(_repo.GetMRStyles(po));

        [HttpGet]
        public IActionResult GetStyles() => Json(_repo.GetAllStyles());

        [HttpGet]
        public IActionResult GetPOsByStyle(string style) => Json(_repo.GetPOsByStyle(style));

        [HttpGet]
        public IActionResult GetMRColours(string po, string style) =>
            Json(_repo.GetMRColours(po, style));

        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult UploadMaterialRequirement(IFormFile file)
        {
            if (file == null || file.Length == 0)
            {
                return Json(new MaterialRequirementUploadResult
                {
                    Success = false,
                    Message = "Please choose a file to upload."
                });
            }

            var ext = Path.GetExtension(file.FileName).ToLowerInvariant();
            if (ext != ".xlsx" && ext != ".xls")
            {
                return Json(new MaterialRequirementUploadResult
                {
                    Success = false,
                    Message = "Please upload an Excel file (.xlsx or .xls)."
                });
            }

            try
            {
                using var stream = file.OpenReadStream();
                var uploadedBy = User?.Identity?.Name ?? "System";
                return Json(_repo.UploadMaterialRequirement(
                    stream, file.FileName, uploadedBy));
            }
            catch (Exception ex)
            {
                return Json(new MaterialRequirementUploadResult
                {
                    Success = false,
                    Message = "Upload failed: " + ex.Message
                });
            }
        }

        [HttpGet]
        public IActionResult GetPurchaseOrders(string search) =>
            Json(_repo.GetPurchaseOrders(search));

        [HttpGet]
        public IActionResult GetStyleByPO(string buyerPO) =>
            Json(new { style = _repo.GetStyleByPO(buyerPO) });

        [HttpGet]
        public IActionResult GetRNumbers(string search) =>
            Json(_repo.GetRNumbers(search));

        [HttpGet]
        public IActionResult LookupRNumber(string rNumber)
        {
            if (string.IsNullOrWhiteSpace(rNumber))
            {
                return Json(new RNumberLookupResult
                {
                    Found = false,
                    Message = "Select or type a Ref No."
                });
            }

            return Json(_repo.LookupRNumber(rNumber.Trim()));
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult ConfirmIssue([FromBody] AccessoriesIssueSubmitModel model)
        {
            var error = Validate(model);
            if (error != null)
                return Json(Failure(error));

            try
            {
                var createdBy = User?.Identity?.Name ?? "System";
                var (headerId, issueNumber) = _repo.SaveIssue(model, createdBy);

                return Json(new OperationResult
                {
                    Success = true,
                    HeaderId = headerId,
                    IssueNumber = issueNumber,
                    Message = $"Issue confirmed successfully. Reference #{headerId}."
                });
            }
            catch (Exception ex)
            {
                return Json(Failure("Save failed: " + ex.Message));
            }
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult SaveBarcodeMismatch([FromBody] BarcodeMismatchSubmitModel model)
        {
            if (model?.Lines == null || !model.Lines.Any())
                return Json(Failure("Add at least one Ref No."));

            var duplicate = FindDuplicate(model.Lines.Select(l => l.RNumber));
            if (duplicate != null)
                return Json(Failure(DuplicateMessage(duplicate)));

            foreach (var line in model.Lines)
            {
                if (!line.SourceDetailId.HasValue)
                    return Json(Failure($"Ref No {line.RNumber} has no source stock line."));
                if (line.ExcessQty < 0 || line.ShortQty < 0)
                    return Json(Failure($"Excess / Short cannot be negative (Ref No {line.RNumber})."));
            }

            if (model.Lines.All(l => l.ExcessQty == 0m && l.ShortQty == 0m))
                return Json(Failure("Enter an Excess (+) or Short (-) value on at least one row."));

            try
            {
                var updatedBy = User?.Identity?.Name ?? "System";
                return Json(_repo.SaveBarcodeMismatch(model, updatedBy));
            }
            catch (Exception ex)
            {
                return Json(Failure("Save failed: " + ex.Message));
            }
        }

        // GET: excess barcode print history (Barcode Mismatch tab), paginated 10/page.
        [HttpGet]
        public IActionResult GetExcessHistory(DateTime? from, DateTime? to, int page = 1, int pageSize = 10) =>
            Json(_repo.GetExcessHistory(from, to, page, pageSize));

        // Marks the given AccessoriesExcessHistory rows Printed - called the moment
        // the print modal's Print button is clicked, same UX as the Split screen.
        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult MarkExcessPrinted([FromBody] List<int> ids)
        {
            var updatedBy = User?.Identity?.Name ?? "System";
            var count = _repo.MarkExcessPrinted(ids, updatedBy);
            return Json(new { success = true, updated = count });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult GeneratePackingList([FromBody] AccessoriesIssueSubmitModel model)
        {
            var error = Validate(model);
            if (error != null)
                return Json(new { success = false, message = error });

            var packing = BuildPackingList(model, ResolvePackingListNo(model,
                "DN-" + model.FactoryCode + "-" + DateTime.Now.ToString("yyyyMMdd-HHmmss")));
            return Json(new { success = true, packing });
        }

        // Rebuilds the same dispatch note / stores issuing note PDF payload for an
        // already-confirmed issue, from the data SaveIssue persisted - so it can be
        // redownloaded later (e.g. if the download prompt was missed at confirm
        // time) by Header Id.
        [HttpGet]
        public IActionResult GetSavedPackingList(int headerId)
        {
            var model = _repo.GetSavedIssue(headerId);
            if (model == null)
                return Json(new { success = false, message = $"No issue found for Reference #{headerId}." });

            var packing = BuildPackingList(model, ResolvePackingListNo(model, "DN-" + model.FactoryCode + "-H" + headerId));
            return Json(new { success = true, packing });
        }

        // Production tab history list: latest 10 (default) confirmed issues,
        // optionally narrowed by MRN Number, Factory, and/or Issue Date range.
        [HttpGet]
        public IActionResult GetProductionHistory(string mrnNumber, string factoryCode, DateTime? fromDate, DateTime? toDate) =>
            Json(_repo.GetProductionIssueHistory(mrnNumber, factoryCode, fromDate, toDate));

        // MRN Number autosuggest for the Production tab history filter's type-ahead.
        [HttpGet]
        public IActionResult GetMrnNumbers(string search) =>
            Json(_repo.GetIssuedMrnNumbers(search));

        // Inter Factory tab history list: latest 10 (default) confirmed
        // transfers, optionally narrowed by Issue No, Factory, and/or Issue
        // Date range - there's no MRN Number to search Inter Factory
        // transfers by, so the auto-generated Issue No stands in for it here.
        [HttpGet]
        public IActionResult GetInterFactoryHistory(string issueNo, string factoryCode, DateTime? fromDate, DateTime? toDate) =>
            Json(_repo.GetInterFactoryIssueHistory(issueNo, factoryCode, fromDate, toDate));

        // InterFactory transfers have no MRN Number, so their auto-generated
        // Issue Number (e.g. "TRF-000123") doubles as the D/N No printed on the
        // dispatch note - that way the first download and every later reprint
        // (by Header Id) print the same number. Production issues have no
        // Issue Number, so they keep the caller's fallback.
        private static string ResolvePackingListNo(AccessoriesIssueSubmitModel model, string fallback) =>
            !string.IsNullOrWhiteSpace(model.IssueNumber) ? model.IssueNumber : fallback;

        private PackingListResult BuildPackingList(AccessoriesIssueSubmitModel model, string packingListNo)
        {
            // Company header block (name/address/tel/email) printed centered at the
            // top of the dispatch note - same fields as Factory Management.
            var factories = _repo.GetFactories();
            var fromFactory = factories.FirstOrDefault(f =>
                string.Equals(f.FactoryCode, model.FactoryCode, StringComparison.OrdinalIgnoreCase));
            var toFactory = string.IsNullOrWhiteSpace(model.ToFactoryCode) ? null : factories.FirstOrDefault(f =>
                string.Equals(f.FactoryCode, model.ToFactoryCode, StringComparison.OrdinalIgnoreCase));

            return new PackingListResult
            {
                PackingListNo = packingListNo,
                IssueType = model.IssueType,
                FactoryCode = model.FactoryCode,
                ToFactoryCode = model.ToFactoryCode,
                MRNNumber = model.MRNNumber,
                IssueNumber = model.IssueNumber,
                LineNo = model.LineNo,
                PONumber = model.PONumber,
                Style = model.Style,
                Colour = model.Colour,
                IssueDate = model.IssueDate ?? DateTime.Now,
                NoOfPackages = model.NoOfPackages,
                PoStyles = model.PoStyles,
                Lines = model.Lines,
                FactoryName = fromFactory?.FactoryName,
                FactoryAddress = fromFactory?.Address,
                FactoryTelephone = fromFactory?.Telephone,
                FactoryEmail = fromFactory?.Email,
                ToFactoryName = toFactory?.FactoryName,
                ToFactoryAddress = toFactory?.Address
            };
        }

        private static string Validate(AccessoriesIssueSubmitModel model)
        {
            if (model == null)
                return "No data received.";
            

            if (string.Equals(model.IssueType, "InterFactory", StringComparison.OrdinalIgnoreCase))
            {
                if (string.IsNullOrWhiteSpace(model.FactoryCode))
                    return "Please select the From Factory.";
                if (string.IsNullOrWhiteSpace(model.ToFactoryCode))
                    return "Please select the To Factory.";
                if (string.Equals(model.FactoryCode, model.ToFactoryCode,
                    StringComparison.OrdinalIgnoreCase))
                    return "From and To factory cannot be the same.";
            }
            else if (string.IsNullOrWhiteSpace(model.FactoryCode))
            {
                return "Please select a Factory.";
            }

            // MRN Number is how a confirmed Production issue's stores issuing
            // note gets found and reprinted later, so it's mandatory here.
            if (string.Equals(model.IssueType, "Production", StringComparison.OrdinalIgnoreCase) &&
                string.IsNullOrWhiteSpace(model.MRNNumber))
            {
                return "MRN Number is required.";
            }

            if (model.Lines == null || !model.Lines.Any())
                return "Add at least one Ref No before confirming.";

            var duplicate = FindDuplicate(model.Lines.Select(l => l.RNumber));
            if (duplicate != null)
                return DuplicateMessage(duplicate);

            foreach (var line in model.Lines)
            {
                if (string.IsNullOrWhiteSpace(line.RNumber))
                    return "One of the rows has a blank Ref No.";

                // UpdateQty is a barcode-recount correction; 0 means no
                // correction was recorded (not "counted zero"), so fall
                // back to the originally received Qty.
                var available = (line.UpdateQty.HasValue && line.UpdateQty.Value > 0)
                    ? line.UpdateQty.Value
                    : line.Qty;

                if (line.IssuQty <= 0)
                    return $"Issue Qty must be greater than 0 (Ref No {line.RNumber}).";
                if (line.IssuQty > available)
                    return $"Issue Qty exceeds available stock (Ref No {line.RNumber}).";
                if (line.UpdateQty.HasValue && line.UpdateQty.Value < 0)
                    return $"Update Qty cannot be negative (Ref No {line.RNumber}).";
            }

            return null;
        }

        private static string FindDuplicate(System.Collections.Generic.IEnumerable<string> values)
        {
            return values
                .Where(v => !string.IsNullOrWhiteSpace(v))
                .Select(v => v.Trim())
                .GroupBy(v => v, StringComparer.OrdinalIgnoreCase)
                .Where(g => g.Count() > 1)
                .Select(g => g.Key)
                .FirstOrDefault();
        }

        private static string DuplicateMessage(string refNo) =>
            $"Duplicate scan error: Ref No {refNo} is already added.";

        private static OperationResult Failure(string message) =>
            new OperationResult { Success = false, Message = message };
    }
}
