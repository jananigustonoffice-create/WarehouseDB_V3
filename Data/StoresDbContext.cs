using Microsoft.EntityFrameworkCore;
using StoresManagementSystem.Models;

namespace StoresManagementSystem.Data
{
    public class StoresDbContext : DbContext
    {
        public StoresDbContext(DbContextOptions<StoresDbContext> options) : base(options)
        {

        }

        public DbSet<Factory> Factory { get; set; }
        public DbSet<WareHouse> WareHouse { get; set; }
        public DbSet<Buyer> Buyer { get; set; }
        public DbSet<Supplier> Supplier { get; set; }
        public DbSet<Category> CategoryMaster { get; set; }
        public DbSet<SubCategory> SubCategoryMaster { get; set; }
        public DbSet<ItemMaster> ItemMaster { get; set; }
        public DbSet<Location> Location { get; set; }
        public DbSet<Invoice> InvoiceDetails { get; set; }
        public DbSet<InvoiceItem> InvoiceItemDetails { get; set; }
        public DbSet<Register> Register { get; set; }
        public DbSet<PasswordResetRequest> PasswordResetRequests { get; set; }
        public DbSet<Unloading> Unloading { get; set; }
        public DbSet<POMaster> POMasters { get; set; }
        public DbSet<PODetail> PODetails { get; set; }
        public DbSet<StyleMaster> StyleMasters { get; set; }
        public DbSet<ConsumptionMaster> ConsumptionMasters { get; set; }
        public DbSet<ConsumptionDetail> ConsumptionDetails { get; set; }
        public DbSet<MRN> MRNMasters { get; set; }
        public DbSet<MRNDetails> MRNDetails { get; set; }
        public DbSet<Issuing> Issuing { get; set; }
        public DbSet<IssuingDetail> IssuingDetails { get; set; }
        public DbSet<ManualTransfer> ManualTransfers { get; set; }
        public DbSet<ManualTransferDetail> ManualTransferDetails { get; set; }
        public DbSet<SizeMaster> SizeMasters { get; set; }
        public DbSet<UOMMaster> UOMMasters { get; set; }
        public DbSet<ContainerMaster> ContainerMasters { get; set; }

        public DbSet<ColorMaster> ColorMasters { get; set; }

        // Add these properties inside your StoresDbContext class
        public DbSet<AccessoriesHeader> AccessoriesHeaders { get; set; }
        public DbSet<AccessoriesDetail> AccessoriesDetails { get; set; }
        public DbSet<AccessoriesSplitHistory> AccessoriesSplitHistory { get; set; }
        public DbSet<AccessoriesReturn> AccessoriesReturns { get; set; }

        // ✅ ADDED - Screen-wise privileges
        public DbSet<Department> Departments { get; set; }
        public DbSet<Role> Roles { get; set; }
        public DbSet<Screen> Screens { get; set; }
        public DbSet<RoleScreenPermission> RoleScreenPermissions { get; set; }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);

            // Configure Factory entity
            modelBuilder.Entity<Factory>(entity =>
            {
                entity.HasKey(e => e.FactoryCode);
                entity.Property(e => e.FactoryCode).HasMaxLength(50).IsRequired();
                entity.Property(e => e.FactoryName).HasMaxLength(100).IsRequired();
            });

            // Configure the relationship between Location and Factory
            modelBuilder.Entity<Location>()
                .HasOne(l => l.Factory)
                .WithMany()
                .HasForeignKey(l => l.FactoryCode)
                .OnDelete(DeleteBehavior.Restrict);

            // Configure the relationship between Location and Warehouse
            modelBuilder.Entity<Location>()
                .HasOne(l => l.WareHouse)
                .WithMany()
                .HasForeignKey(l => l.WareHouseCode)
                .OnDelete(DeleteBehavior.Restrict);

            // Configure Warehouse and Factory relationship
            modelBuilder.Entity<WareHouse>()
                .HasOne(w => w.Factory)
                .WithMany()
                .HasForeignKey(w => w.FactoryCode)
                .OnDelete(DeleteBehavior.Cascade);

            // Configure Invoice and InvoiceItem relationship
            modelBuilder.Entity<InvoiceItem>()
                .HasOne(ii => ii.Invoice)
                .WithMany(i => i.InvoiceItems)
                .HasForeignKey(ii => ii.InvoiceID);

            // Add unique constraint for UserId
            modelBuilder.Entity<Register>()
                .HasIndex(r => r.UserId)
                .IsUnique();

            modelBuilder.Entity<Register>()
                .Property(r => r.DepartmentName)
                .IsRequired(false);

            modelBuilder.Entity<PasswordResetRequest>(entity =>
            {
                entity.ToTable("PasswordResetRequests");
                entity.HasKey(e => e.Id);
                entity.Property(e => e.Id).ValueGeneratedOnAdd();
                entity.Property(e => e.DepartmentName).IsRequired(false);
                entity.Property(e => e.ProcessedBy).IsRequired(false);
                entity.Property(e => e.ProcessedDate).IsRequired(false);
                entity.HasIndex(e => new { e.UserId, e.Status });
            });

            // Add index for SequenceNumber in InvoiceItemDetails for faster lookups
            modelBuilder.Entity<InvoiceItem>()
                .HasIndex(i => i.SequenceNumber);

            // Add index for ReferenceNumber in Unloading for faster lookups
            modelBuilder.Entity<Unloading>()
                .HasIndex(u => u.ReferenceNumber);

            // Configure POMaster entity
            modelBuilder.Entity<POMaster>(entity =>
            {
                entity.HasKey(e => e.Id);
                entity.Property(e => e.Id).ValueGeneratedOnAdd();

                entity.HasMany(e => e.PODetails)
                      .WithOne(d => d.POMaster)
                      .HasForeignKey(d => d.POMasterId)
                      .OnDelete(DeleteBehavior.Cascade)
                      .IsRequired();
            });

            // Configure PODetail entity
            modelBuilder.Entity<PODetail>(entity =>
            {
                entity.HasKey(e => e.Id);
                entity.Property(e => e.Id).ValueGeneratedOnAdd();

                entity.HasOne(d => d.POMaster)
                      .WithMany(m => m.PODetails)
                      .HasForeignKey(d => d.POMasterId)
                      .OnDelete(DeleteBehavior.Cascade)
                      .IsRequired();
            });

            // Configure StyleMaster entity
            modelBuilder.Entity<StyleMaster>(entity =>
            {
                entity.HasKey(e => e.Id);
                entity.Property(e => e.Id).ValueGeneratedOnAdd();
                entity.Property(e => e.Model).IsRequired().HasMaxLength(50);
                entity.Property(e => e.ItemCode).IsRequired().HasMaxLength(500);
                entity.Property(e => e.BuyerCode).IsRequired().HasMaxLength(50);

                entity.HasIndex(e => new { e.Model, e.BuyerCode }).IsUnique();

                entity.HasOne(s => s.Buyer)
                      .WithMany()
                      .HasForeignKey(s => s.BuyerCode)
                      .HasPrincipalKey(b => b.BCode)
                      .OnDelete(DeleteBehavior.Restrict);
            });

            // Configure relationships for Consumption
            modelBuilder.Entity<ConsumptionDetail>()
                .HasOne(cd => cd.ConsumptionMaster)
                .WithMany(cm => cm.ConsumptionDetails)
                .HasForeignKey(cd => cd.ConId)
                .OnDelete(DeleteBehavior.Cascade);

            // Configure MRNMaster entity
            modelBuilder.Entity<MRN>(entity =>
            {
                entity.ToTable("MRNMasters");
                entity.HasKey(e => e.MRNId);
                entity.Property(e => e.MRNId).ValueGeneratedOnAdd();
                entity.Property(e => e.MRNNo).IsRequired().HasMaxLength(50);

                entity.HasIndex(e => e.MRNNo).IsUnique();

                entity.HasOne(m => m.Factory)
                      .WithMany()
                      .HasForeignKey(m => m.FactoryCode)
                      .OnDelete(DeleteBehavior.Restrict);

                entity.HasOne(m => m.Buyer)
                      .WithMany()
                      .HasForeignKey(m => m.BuyerCode)
                      .OnDelete(DeleteBehavior.Restrict);
            });

            // Configure MRNDetails entity
            modelBuilder.Entity<MRNDetails>(entity =>
            {
                entity.ToTable("MRNDetails");
                entity.HasKey(e => e.DetailId);
                entity.Property(e => e.DetailId).ValueGeneratedOnAdd();

                entity.HasOne(d => d.MRN)
                      .WithMany(m => m.MRNDetails)
                      .HasForeignKey(d => d.MRNId)
                      .OnDelete(DeleteBehavior.Cascade);
            });

            // Configure Issuing entity
            modelBuilder.Entity<Issuing>(entity =>
            {
                entity.HasKey(e => e.Id);
                entity.Property(e => e.Id).ValueGeneratedOnAdd();

                entity.HasOne(e => e.FromFactory)
                      .WithMany()
                      .HasForeignKey(e => e.FromFactoryCode)
                      .OnDelete(DeleteBehavior.Restrict)
                      .IsRequired();

                entity.HasOne(e => e.ToFactory)
                      .WithMany()
                      .HasForeignKey(e => e.ToFactoryCode)
                      .OnDelete(DeleteBehavior.Restrict);

                entity.HasOne(e => e.ToWarehouse)
                      .WithMany()
                      .HasForeignKey(e => e.ToWarehouseCode)
                      .OnDelete(DeleteBehavior.Restrict);
            });

            // Configure IssuingDetail entity
            modelBuilder.Entity<IssuingDetail>(entity =>
            {
                entity.HasKey(e => e.Id);
                entity.Property(e => e.Id).ValueGeneratedOnAdd();

                entity.HasOne(d => d.Issuing)
                      .WithMany(i => i.IssuingDetails)
                      .HasForeignKey(d => d.IssuingId)
                      .OnDelete(DeleteBehavior.Cascade)
                      .IsRequired();
            });

            // Configure SizeMaster entity
            modelBuilder.Entity<SizeMaster>(entity =>
            {
                entity.ToTable("SizeMasters");
                entity.HasKey(e => e.SizeID);
                entity.Property(e => e.SizeID).ValueGeneratedOnAdd();
                entity.Property(e => e.SizeCode).IsRequired().HasMaxLength(50);
                entity.Property(e => e.CategoryCode).IsRequired().HasMaxLength(20);

                entity.HasIndex(e => new { e.SizeCode, e.CategoryCode }).IsUnique();

                entity.HasOne(s => s.Category)
                      .WithMany()
                      .HasForeignKey(s => s.CategoryCode)
                      .HasPrincipalKey(c => c.CategoryCode)
                      .OnDelete(DeleteBehavior.Restrict);
            });

            // Configure UOMMaster entity
            modelBuilder.Entity<UOMMaster>(entity =>
            {
                entity.ToTable("UOMMasters");
                entity.HasKey(e => e.UOMId);
                entity.Property(e => e.UOMId).ValueGeneratedOnAdd();
                entity.Property(e => e.UOMCode).IsRequired().HasMaxLength(20);
                entity.Property(e => e.UOMName).IsRequired().HasMaxLength(100);
                entity.Property(e => e.IsActive).IsRequired();
                entity.HasIndex(e => e.UOMCode).IsUnique();
            });

            // ✅ ADDED - Configure ContainerMaster entity
            modelBuilder.Entity<ContainerMaster>(entity =>
            {
                entity.ToTable("ContainerMasters");
                entity.HasKey(e => e.ContainerId);
                entity.Property(e => e.ContainerId).ValueGeneratedOnAdd();
                entity.Property(e => e.ContainerType).IsRequired().HasMaxLength(50);
                entity.Property(e => e.BarcodePrefix).IsRequired().HasMaxLength(55);
                entity.Property(e => e.IsActive).HasDefaultValue(true);
                entity.HasIndex(e => e.ContainerType).IsUnique();
            });


            // In OnModelCreating method - Add configuration
            modelBuilder.Entity<ColorMaster>(entity =>
            {
                entity.ToTable("ColorMasters");
                entity.HasKey(e => e.ColorId);
                entity.Property(e => e.ColorId).ValueGeneratedOnAdd();
                entity.Property(e => e.ColorCode).IsRequired().HasMaxLength(20);
                entity.Property(e => e.ColorName).IsRequired().HasMaxLength(100);
                entity.Property(e => e.ShortName).HasMaxLength(20);
                entity.Property(e => e.IsActive).HasDefaultValue(true);
                entity.HasIndex(e => e.ColorCode).IsUnique();
            });

            // Add this inside your OnModelCreating method
            modelBuilder.Entity<AccessoriesDetail>(entity =>
            {
                entity.HasOne(d => d.Header)
                      .WithMany(p => p.Details)
                      .HasForeignKey(d => d.HeaderId)
                      .OnDelete(DeleteBehavior.Cascade);

                // R-Number / barcode must be globally unique - a duplicate is a
                // critical data-integrity fault. Filtered so legacy blank rows
                // don't collide. The actual index is created in Program.cs (this
                // project has no EF migrations); this mapping keeps EF in sync.
                entity.HasIndex(e => e.SequenceNumber)
                      .IsUnique()
                      .HasDatabaseName("UX_AccessoriesDetails_SequenceNumber")
                      .HasFilter("[SequenceNumber] IS NOT NULL AND [SequenceNumber] <> ''");
            });

            // ============================================================
            // ✅ ADDED - SCREEN-WISE PRIVILEGES
            // Department -> Roles -> (Role x Screen) permissions
            // ============================================================

            modelBuilder.Entity<Department>(entity =>
            {
                entity.ToTable("Departments");
                entity.HasKey(e => e.DeptId);
                entity.Property(e => e.DeptId).ValueGeneratedOnAdd();
                entity.Property(e => e.DeptCode).IsRequired().HasMaxLength(20);
                entity.Property(e => e.DeptName).IsRequired().HasMaxLength(100);
                entity.Property(e => e.IsActive).HasDefaultValue(true);
                entity.HasIndex(e => e.DeptCode).IsUnique();
            });

            modelBuilder.Entity<Role>(entity =>
            {
                entity.ToTable("Roles");
                entity.HasKey(e => e.RoleId);
                entity.Property(e => e.RoleId).ValueGeneratedOnAdd();
                entity.Property(e => e.RoleCode).IsRequired().HasMaxLength(20);
                entity.Property(e => e.RoleName).IsRequired().HasMaxLength(100);
                entity.Property(e => e.IsActive).HasDefaultValue(true);
                entity.HasIndex(e => e.RoleCode).IsUnique();

                entity.HasOne(r => r.Department)
                      .WithMany(d => d.Roles)
                      .HasForeignKey(r => r.DeptId)
                      .OnDelete(DeleteBehavior.Restrict);
            });

            modelBuilder.Entity<Screen>(entity =>
            {
                entity.ToTable("Screens");
                entity.HasKey(e => e.ScreenId);
                entity.Property(e => e.ScreenId).ValueGeneratedOnAdd();
                entity.Property(e => e.ScreenCode).IsRequired().HasMaxLength(50);
                entity.Property(e => e.ScreenName).IsRequired().HasMaxLength(100);
                entity.Property(e => e.ModuleName).IsRequired().HasMaxLength(50);
                entity.Property(e => e.ControllerName).HasMaxLength(100);
                entity.Property(e => e.DisplayOrder).HasDefaultValue(0);
                entity.Property(e => e.IsActive).HasDefaultValue(true);
                entity.HasIndex(e => e.ScreenCode).IsUnique();
            });

            modelBuilder.Entity<RoleScreenPermission>(entity =>
            {
                entity.ToTable("RoleScreenPermissions");
                entity.HasKey(e => e.PermissionId);
                entity.Property(e => e.PermissionId).ValueGeneratedOnAdd();
                entity.Property(e => e.UpdatedBy).HasMaxLength(100);

                // One permission row per role + screen
                entity.HasIndex(e => new { e.RoleId, e.ScreenId }).IsUnique();

                entity.HasOne(p => p.Role)
                      .WithMany()
                      .HasForeignKey(p => p.RoleId)
                      .OnDelete(DeleteBehavior.Cascade);

                entity.HasOne(p => p.Screen)
                      .WithMany()
                      .HasForeignKey(p => p.ScreenId)
                      .OnDelete(DeleteBehavior.Cascade);
            });
        }
    }
}