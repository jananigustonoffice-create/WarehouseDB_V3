using System.ComponentModel.DataAnnotations.Schema;

namespace StoresManagementSystem.Models
{
    public class PODetail
    {
        public int Id { get; set; }
        public int POMasterId { get; set; }
        public string Size { get; set; }
        public int OrderQty { get; set; }

        // Navigation property
        [ForeignKey("POMasterId")]
        public POMaster POMaster { get; set; }
    }
}