// Models/Register.cs
using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace StoresManagementSystem.Models
{
    [Table("Register", Schema = "dbo")]  
    public class Register
    {
        [Key]
        [Column("Id")]  
        public int Id { get; set; }

        [Required]
        [StringLength(50)]
        [Column("UserId")]  
        public string UserId { get; set; }

        [Required]
        [StringLength(100)]
        [Column("Password")]  
        public string Password { get; set; }

        [Required]
        [StringLength(20)]
        [Column("FactoryCode")]  
        public string FactoryCode { get; set; }

        [Required]
        [StringLength(10)]
        [Column("DepartmentCode")]  
        public string DepartmentCode { get; set; }

        [StringLength(50)]
        [Column("DepartmentName")]
        public string? DepartmentName { get; set; }

        [Required]
        [StringLength(50)]
        [Column("Role")]  
        public string Role { get; set; }

        [Column("IsActive")] 
        public bool IsActive { get; set; } = true;

        [Column("CreatedDate")]
        public DateTime CreatedDate { get; set; } = DateTime.Now;

        [Column("ForcePasswordChange")]
        public bool ForcePasswordChange { get; set; } = false;
    }
}