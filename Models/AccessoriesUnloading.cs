using System;
using System.Collections.Generic;

namespace StoresManagementSystem.Models.AccessoriesUnloading
{
    public class FactoryItem
    {
        public string FactoryCode { get; set; }
        public string FactoryName { get; set; }
    }

    public class LocationItem
    {
        public string LocationCode { get; set; }
        public string LocationName { get; set; }
    }

    public class ItemStatusResult
    {
        public bool Success { get; set; }
        public bool CanProcess { get; set; }
        public string CurrentLocation { get; set; }
        public string Message { get; set; }
    }

    // Result of validating a scanned/typed Location against the Location table.
    public class LocationCheckResult
    {
        public bool Success { get; set; }
        public bool Exists { get; set; }
        public string Message { get; set; }
    }

    public class LocationRefNoPair
    {
        public string Location { get; set; }
        public string ReferenceNumber { get; set; }
    }

    public class StoringSubmitModel
    {
        public int RollCount { get; set; }
        public List<LocationRefNoPair> LocationRefNoPairs { get; set; } = new List<LocationRefNoPair>();
    }

    public class StoringOperationResult
    {
        public bool Success { get; set; }
        public string Message { get; set; }
        public int StoredCount { get; set; }
    }
}