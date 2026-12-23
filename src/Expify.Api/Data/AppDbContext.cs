using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Expify.Api.Data;

// Holds the Identity schema (AspNet* tables) and the owner-scoped receipt tables.
public class AppDbContext(DbContextOptions<AppDbContext> options) : IdentityDbContext<AppUser>(options)
{
    public DbSet<Receipt> Receipts => Set<Receipt>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        // Identity's own configuration first, so ours never overrides the AspNet* tables.
        base.OnModelCreating(builder);

        builder.Entity<Receipt>(receipt =>
        {
            receipt.ToTable("Receipts");
            receipt.HasKey(r => r.Id);
            // Deleting an account deletes its receipts (and their items, below).
            receipt.HasOne<AppUser>()
                .WithMany()
                .HasForeignKey(r => r.UserId)
                .IsRequired()
                .OnDelete(DeleteBehavior.Cascade);
            receipt.Property(r => r.Store).HasMaxLength(200);
            receipt.Property(r => r.PurchaseDate).HasColumnType("date");
            receipt.Property(r => r.Currency).HasMaxLength(3).IsFixedLength().IsUnicode(false);
            receipt.Property(r => r.Total).HasPrecision(10, 2);
            receipt.Property(r => r.PhotoName).HasMaxLength(300);
            receipt.Property(r => r.PhotoContentType).HasMaxLength(50);
            // Every read filters by owner, and the monthly views also by date range.
            receipt.HasIndex(r => new { r.UserId, r.PurchaseDate });
            receipt.HasMany(r => r.Items)
                .WithOne()
                .HasForeignKey(i => i.ReceiptId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<ReceiptItem>(item =>
        {
            // No DbSet of its own (items are reached through Receipt.Items), so name the table explicitly.
            item.ToTable("ReceiptItems");
            item.HasKey(i => i.Id);
            item.Property(i => i.Name).HasMaxLength(200);
            item.Property(i => i.Price).HasPrecision(10, 2);
            item.Property(i => i.Category).HasMaxLength(32);
        });
    }
}
