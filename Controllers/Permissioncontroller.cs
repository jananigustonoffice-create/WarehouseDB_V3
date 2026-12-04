using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using StoresManagementSystem.Attributes;
using StoresManagementSystem.Data;      // <-- your DbContext namespace
using StoresManagementSystem.Models;
using StoresManagementSystem.Services;

namespace StoresManagementSystem.Controllers
{
    [Authorize]
    public class PermissionController : Controller
    {
        private readonly StoresDbContext _db;
        private readonly IPermissionService _permissions;

        public PermissionController(StoresDbContext db, IPermissionService permissions)
        {
            _db = db;
            _permissions = permissions;
        }

        // GET /Permission
        [ScreenPermission("PERMISSION", PermissionAction.View)]
        public async Task<IActionResult> Index()
        {
            ViewBag.Departments = await _db.Departments
                .Where(d => d.IsActive)
                .OrderBy(d => d.DeptName)
                .AsNoTracking()
                .ToListAsync();

            ViewBag.CanEdit = await _permissions.HasAsync(User, "PERMISSION", PermissionAction.Edit);
            return View();
        }

        // GET /Permission/GetMatrix?deptId=1
        [HttpGet]
        [ScreenPermission("PERMISSION", PermissionAction.View)]
        public async Task<IActionResult> GetMatrix(int deptId)
        {
            var roles = await _db.Roles
                .Where(r => r.IsActive && r.DeptId == deptId)
                .OrderBy(r => r.RoleName)
                .Select(r => new RoleColumnDto { RoleId = r.RoleId, RoleCode = r.RoleCode, RoleName = r.RoleName })
                .AsNoTracking()
                .ToListAsync();

            var screens = await _db.Screens
                .Where(s => s.IsActive)
                .OrderBy(s => s.DisplayOrder)
                .Select(s => new ScreenRowDto
                {
                    ScreenId = s.ScreenId,
                    ScreenCode = s.ScreenCode,
                    ScreenName = s.ScreenName,
                    ModuleName = s.ModuleName
                })
                .AsNoTracking()
                .ToListAsync();

            var roleIds = roles.Select(r => r.RoleId).ToList();

            var perms = await _db.RoleScreenPermissions
                .Where(p => roleIds.Contains(p.RoleId))
                .Select(p => new PermissionCellDto
                {
                    RoleId = p.RoleId,
                    ScreenId = p.ScreenId,
                    CanView = p.CanView,
                    CanAdd = p.CanAdd,
                    CanEdit = p.CanEdit,
                    CanDelete = p.CanDelete
                })
                .AsNoTracking()
                .ToListAsync();

            return Json(new PermissionMatrixDto
            {
                DeptId = deptId,
                Roles = roles,
                Screens = screens,
                Permissions = perms
            });
        }

        // POST /Permission/Save
        [HttpPost]
        [ValidateAntiForgeryToken]
        [ScreenPermission("PERMISSION", PermissionAction.Edit)]
        public async Task<IActionResult> Save([FromBody] List<PermissionCellDto> cells)
        {
            if (cells == null || cells.Count == 0)
                return Json(new { success = false, message = "Nothing to save." });

            var user = User.Identity?.Name ?? "system";
            var roleIds = cells.Select(c => c.RoleId).Distinct().ToList();

            var existing = await _db.RoleScreenPermissions
                .Where(p => roleIds.Contains(p.RoleId))
                .ToListAsync();

            foreach (var cell in cells)
            {
                var row = existing.FirstOrDefault(p => p.RoleId == cell.RoleId && p.ScreenId == cell.ScreenId);

                var noRights = !cell.CanView && !cell.CanAdd && !cell.CanEdit && !cell.CanDelete;

                if (row == null)
                {
                    if (noRights) continue;   // don't store empty rows

                    _db.RoleScreenPermissions.Add(new RoleScreenPermission
                    {
                        RoleId = cell.RoleId,
                        ScreenId = cell.ScreenId,
                        CanView = cell.CanView,
                        CanAdd = cell.CanAdd,
                        CanEdit = cell.CanEdit,
                        CanDelete = cell.CanDelete,
                        UpdatedBy = user,
                        UpdatedDate = DateTime.Now
                    });
                }
                else if (noRights)
                {
                    _db.RoleScreenPermissions.Remove(row);
                }
                else
                {
                    row.CanView = cell.CanView;
                    row.CanAdd = cell.CanAdd;
                    row.CanEdit = cell.CanEdit;
                    row.CanDelete = cell.CanDelete;
                    row.UpdatedBy = user;
                    row.UpdatedDate = DateTime.Now;
                }
            }

            await _db.SaveChangesAsync();

            // Affected roles must re-read their rights on the next request
            var affectedCodes = await _db.Roles
                .Where(r => roleIds.Contains(r.RoleId))
                .Select(r => r.RoleCode)
                .ToListAsync();

            foreach (var code in affectedCodes)
                _permissions.ClearCache(code);

            return Json(new { success = true, message = $"Privileges saved for {affectedCodes.Count} role(s)." });
        }
    }
}