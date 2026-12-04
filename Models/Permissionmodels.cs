using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace StoresManagementSystem.Models
{
    [Table("Departments")]
    public class Department
    {
        [Key] public int DeptId { get; set; }

        [Required, StringLength(20)]
        public string DeptCode { get; set; }

        [Required, StringLength(100)]
        public string DeptName { get; set; }

        public bool IsActive { get; set; } = true;

        public ICollection<Role> Roles { get; set; }
    }

    [Table("Roles")]
    public class Role
    {
        [Key] public int RoleId { get; set; }

        [Required, StringLength(20)]
        public string RoleCode { get; set; }        // WM, WE, IM, IE, CE, PE, ME, IT

        [Required, StringLength(100)]
        public string RoleName { get; set; }

        public int? DeptId { get; set; }

        [ForeignKey("DeptId")]
        public Department Department { get; set; }

        public bool IsActive { get; set; } = true;
    }

    [Table("Screens")]
    public class Screen
    {
        [Key] public int ScreenId { get; set; }

        [Required, StringLength(50)]
        public string ScreenCode { get; set; }      // FACTORY, INVOICE, RPT_GRN ...

        [Required, StringLength(100)]
        public string ScreenName { get; set; }

        [Required, StringLength(50)]
        public string ModuleName { get; set; }      // Master Setup / Module Management / Reports

        [StringLength(100)]
        public string ControllerName { get; set; }

        public int DisplayOrder { get; set; }
        public bool IsActive { get; set; } = true;
    }

    [Table("RoleScreenPermissions")]
    public class RoleScreenPermission
    {
        [Key] public int PermissionId { get; set; }

        public int RoleId { get; set; }
        [ForeignKey("RoleId")] public Role Role { get; set; }

        public int ScreenId { get; set; }
        [ForeignKey("ScreenId")] public Screen Screen { get; set; }

        public bool CanView { get; set; }
        public bool CanAdd { get; set; }
        public bool CanEdit { get; set; }
        public bool CanDelete { get; set; }

        [StringLength(100)] public string UpdatedBy { get; set; }
        public DateTime UpdatedDate { get; set; } = DateTime.Now;
    }

    // ------------------------------------------------------------------
    // DTOs used by the matrix screen
    // ------------------------------------------------------------------
    public enum PermissionAction { View = 0, Add = 1, Edit = 2, Delete = 3 }

    public class PermissionFlags
    {
        public bool CanView { get; set; }
        public bool CanAdd { get; set; }
        public bool CanEdit { get; set; }
        public bool CanDelete { get; set; }

        public bool Has(PermissionAction action) => action switch
        {
            PermissionAction.View => CanView,
            PermissionAction.Add => CanAdd,
            PermissionAction.Edit => CanEdit,
            PermissionAction.Delete => CanDelete,
            _ => false
        };
    }

    public class RoleColumnDto
    {
        public int RoleId { get; set; }
        public string RoleCode { get; set; }
        public string RoleName { get; set; }
    }

    public class ScreenRowDto
    {
        public int ScreenId { get; set; }
        public string ScreenCode { get; set; }
        public string ScreenName { get; set; }
        public string ModuleName { get; set; }
    }

    /// <summary>One cell of the matrix (role x screen).</summary>
    public class PermissionCellDto
    {
        public int RoleId { get; set; }
        public int ScreenId { get; set; }
        public bool CanView { get; set; }
        public bool CanAdd { get; set; }
        public bool CanEdit { get; set; }
        public bool CanDelete { get; set; }
    }

    /// <summary>Payload returned to / posted from the matrix UI.</summary>
    public class PermissionMatrixDto
    {
        public int DeptId { get; set; }
        public List<RoleColumnDto> Roles { get; set; } = new();
        public List<ScreenRowDto> Screens { get; set; } = new();
        public List<PermissionCellDto> Permissions { get; set; } = new();
    }
}