using DocumentManagement.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace DocumentManagement.Api.Data;

public class ApplicationDbContext(DbContextOptions<ApplicationDbContext> options) : DbContext(options)
{
    public DbSet<Document> Documents => Set<Document>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.Entity<Document>(entity =>
        {
            entity.ToTable("Documents");

            entity.HasKey(document => document.Id);

            entity.Property(document => document.Id)
                .ValueGeneratedOnAdd();

            entity.Property(document => document.OriginalFileName)
                .IsRequired()
                .HasMaxLength(255);

            entity.Property(document => document.StoredFileName)
                .IsRequired()
                .HasMaxLength(255);

            entity.Property(document => document.ContentType)
                .IsRequired()
                .HasMaxLength(255);

            entity.Property(document => document.UploadedAt)
                .IsRequired()
                .HasColumnType("timestamp with time zone");
        });
    }
}
