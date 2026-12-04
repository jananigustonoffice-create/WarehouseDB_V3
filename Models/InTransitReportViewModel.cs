using System.Collections.Generic;

namespace StoresManagementSystem.Models
{
    public class InTransitReportViewModel
    {
        public List<Factory> Factories { get; set; }
        public string SelectedFactoryCode { get; set; }
    }
}