// Models/RegisterViewModel.cs
using System.ComponentModel.DataAnnotations;

namespace StoresManagementSystem.Models
{
    public class RegisterViewModel
    {
        [Required(ErrorMessage = "User ID is required")]
        [StringLength(50, ErrorMessage = "User ID cannot exceed 50 characters")]
        [Display(Name = "User ID")]
        public string UserId { get; set; }

        [Required(ErrorMessage = "Password is required")]
        [StringLength(100, MinimumLength = 6, ErrorMessage = "Password must be at least 6 characters")]
        [DataType(DataType.Password)]

        [Display(Name = "Password")]
        public string Password { get; set; }

        [DataType(DataType.Password)]
        [Display(Name = "Confirm Password")]
        [Compare("Password", ErrorMessage = "The password and confirmation password do not match.")]
        public string ConfirmPassword { get; set; }

        [Required(ErrorMessage = "Factory is required")]
        [Display(Name = "Factory")]
        public string FactoryCode { get; set; }

        [Required(ErrorMessage = "Department is required")]
        [Display(Name = "Department")]
        public string DepartmentCode { get; set; }

        [Required(ErrorMessage = "Role is required")]
        [Display(Name = "Role")]
        public string Role { get; set; }

        public bool IsActive { get; set; } = true;
    }

    public class FactoryViewModel
    {
        public string FactoryCode { get; set; }
        public string FactoryName { get; set; }
    }

    public class DepartmentViewModel
    {
        public string DepartmentCode { get; set; }
        public string DepartmentName { get; set; }
    }

    public class RoleViewModel
    {
        public string RoleCode { get; set; }
        public string RoleName { get; set; }
    }
}