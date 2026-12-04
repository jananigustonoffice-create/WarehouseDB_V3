// Models/PasswordResetViewModels.cs
using System;
using System.ComponentModel.DataAnnotations;

namespace StoresManagementSystem.Models
{
    public class ForgotPasswordViewModel
    {
        [Required(ErrorMessage = "Factory is required")]
        [Display(Name = "Factory")]
        public string FactoryCode { get; set; }

        [Required(ErrorMessage = "User ID is required")]
        [StringLength(50)]
        [Display(Name = "User ID")]
        public string UserId { get; set; }
    }

    public class ChangePasswordViewModel
    {
        [Required(ErrorMessage = "New password is required")]
        [StringLength(100, MinimumLength = 4, ErrorMessage = "Password must be at least 4 characters")]
        [DataType(DataType.Password)]
        [Display(Name = "New Password")]
        public string NewPassword { get; set; }

        [Required(ErrorMessage = "Please confirm the new password")]
        [DataType(DataType.Password)]
        [Compare("NewPassword", ErrorMessage = "Passwords do not match")]
        [Display(Name = "Confirm Password")]
        public string ConfirmPassword { get; set; }
    }

    public class ResolveResetRequestViewModel
    {
        public int RequestId { get; set; }

        [Required(ErrorMessage = "New password is required")]
        [StringLength(100, MinimumLength = 4, ErrorMessage = "Password must be at least 4 characters")]
        public string NewPassword { get; set; }
    }

    public class PendingResetRequestViewModel
    {
        public int Id { get; set; }
        public string UserId { get; set; }
        public string FactoryCode { get; set; }
        public string DepartmentName { get; set; }
        public string Role { get; set; }
        public DateTime RequestedDate { get; set; }
    }
}
