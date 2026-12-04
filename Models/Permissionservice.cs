using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using StoresManagementSystem.Data;
using StoresManagementSystem.Models;

namespace StoresManagementSystem.Services
{
    public interface IPermissionService
    {
        Task<Dictionary<string, PermissionFlags>> GetRolePermissionsAsync(string roleCode);
        Task<bool> HasAsync(string roleCode, string screenCode, PermissionAction action);
        Task<bool> HasAsync(ClaimsPrincipal user, string screenCode, PermissionAction action);
        Task<PermissionFlags> GetFlagsAsync(ClaimsPrincipal user, string screenCode);
        Task<bool> IsSuperRoleAsync(ClaimsPrincipal user);
        void ClearCache(string roleCode = null);
    }

    public class PermissionService : IPermissionService
    {
        private readonly StoresDbContext _db;
        private readonly IMemoryCache _cache;

        public PermissionService(StoresDbContext db, IMemoryCache cache)
        {
            _db = db;
            _cache = cache;
        }

        private static string CacheKey(string roleCode) => $"perm::{roleCode?.ToUpperInvariant()}";
        private static string SuperKey(string roleCode) => $"super::{roleCode?.ToUpperInvariant()}";

        // ==================================================================
        // SUPER ROLES  -  full rights on every screen
        //   - RoleCode is "IT", OR
        //   - RoleName contains "Manager"  (Warehouse Manager, Inspection Manager...)
        //   - RoleName contains "IT"
        // Everyone else is limited to what the privilege matrix says.
        // ==================================================================
        private async Task<bool> IsSuperRoleAsync(string roleCode)
        {
            if (string.IsNullOrWhiteSpace(roleCode)) return false;

            if (_cache.TryGetValue(SuperKey(roleCode), out bool cached))
                return cached;

            var role = await _db.Roles
                .AsNoTracking()
                .FirstOrDefaultAsync(r => r.RoleCode == roleCode);

            var isSuper = role != null &&
                (role.RoleCode.Equals("IT", StringComparison.OrdinalIgnoreCase)
                 || (role.RoleName ?? "").Contains("Manager", StringComparison.OrdinalIgnoreCase)
                 || (role.RoleName ?? "").Contains("IT", StringComparison.OrdinalIgnoreCase));

            _cache.Set(SuperKey(roleCode), isSuper, TimeSpan.FromMinutes(30));
            return isSuper;
        }

        public Task<bool> IsSuperRoleAsync(ClaimsPrincipal user)
            => IsSuperRoleAsync(GetRoleCode(user));

        // ==================================================================
        // MATRIX LOOKUP (cached per role for 30 minutes)
        // ==================================================================
        public async Task<Dictionary<string, PermissionFlags>> GetRolePermissionsAsync(string roleCode)
        {
            if (string.IsNullOrWhiteSpace(roleCode))
                return new Dictionary<string, PermissionFlags>(StringComparer.OrdinalIgnoreCase);

            if (_cache.TryGetValue(CacheKey(roleCode), out Dictionary<string, PermissionFlags> cached))
                return cached;

            var rows = await (from p in _db.RoleScreenPermissions
                              join r in _db.Roles on p.RoleId equals r.RoleId
                              join s in _db.Screens on p.ScreenId equals s.ScreenId
                              where r.RoleCode == roleCode && s.IsActive
                              select new
                              {
                                  s.ScreenCode,
                                  p.CanView,
                                  p.CanAdd,
                                  p.CanEdit,
                                  p.CanDelete
                              }).AsNoTracking().ToListAsync();

            var map = rows.ToDictionary(
                x => x.ScreenCode,
                x => new PermissionFlags
                {
                    CanView = x.CanView,
                    CanAdd = x.CanAdd,
                    CanEdit = x.CanEdit,
                    CanDelete = x.CanDelete
                },
                StringComparer.OrdinalIgnoreCase);

            _cache.Set(CacheKey(roleCode), map, TimeSpan.FromMinutes(30));
            return map;
        }

        // ==================================================================
        // CHECKS
        // ==================================================================
        public async Task<bool> HasAsync(string roleCode, string screenCode, PermissionAction action)
        {
            if (string.IsNullOrWhiteSpace(roleCode)) return false;

            if (await IsSuperRoleAsync(roleCode)) return true;

            var map = await GetRolePermissionsAsync(roleCode);
            return map.TryGetValue(screenCode, out var flags) && flags.Has(action);
        }

        public Task<bool> HasAsync(ClaimsPrincipal user, string screenCode, PermissionAction action)
            => HasAsync(GetRoleCode(user), screenCode, action);

        public async Task<PermissionFlags> GetFlagsAsync(ClaimsPrincipal user, string screenCode)
        {
            var roleCode = GetRoleCode(user);

            if (await IsSuperRoleAsync(roleCode))
                return new PermissionFlags { CanView = true, CanAdd = true, CanEdit = true, CanDelete = true };

            var map = await GetRolePermissionsAsync(roleCode);
            return map.TryGetValue(screenCode, out var flags) ? flags : new PermissionFlags();
        }

        // ==================================================================
        // CACHE
        // ==================================================================
        public void ClearCache(string roleCode = null)
        {
            if (!string.IsNullOrWhiteSpace(roleCode))
            {
                _cache.Remove(CacheKey(roleCode));
                _cache.Remove(SuperKey(roleCode));
                return;
            }

            foreach (var code in _db.Roles.AsNoTracking().Select(r => r.RoleCode).ToList())
            {
                _cache.Remove(CacheKey(code));
                _cache.Remove(SuperKey(code));
            }
        }

        internal static string GetRoleCode(ClaimsPrincipal user)
            => user?.FindFirst(ClaimTypes.Role)?.Value;
    }
}