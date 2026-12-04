// Models/LoginViewModel.cs
using System.ComponentModel.DataAnnotations;

namespace StoresManagementSystem.Models
{
    public class LoginViewModel
    {
        [Required(ErrorMessage = "Factory is required")]
        [Display(Name = "Factory")]
        public string FactoryCode { get; set; }

        [Required(ErrorMessage = "User ID is required")]
        [StringLength(50, ErrorMessage = "User ID cannot exceed 50 characters")]
        [Display(Name = "User ID")]
        public string UserId { get; set; }

        [Required(ErrorMessage = "Password is required")]
        [StringLength(100, ErrorMessage = "Password cannot exceed 100 characters")]
        [DataType(DataType.Password)]
        [Display(Name = "Password")]
        public string Password { get; set; }

        [Display(Name = "Role")]
        public string Role { get; set; }

        [Display(Name = "Remember me")]
        public bool RememberMe { get; set; }
    }

    public class UserInfoResponse
    {
        public string UserId { get; set; }
        public string Role { get; set; }
        public string RoleName { get; set; }
        public string DepartmentCode { get; set; }
        public string DepartmentName { get; set; }
        public bool IsActive { get; set; }
    }
}