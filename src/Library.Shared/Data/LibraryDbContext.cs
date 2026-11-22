using Library.Shared.Models;
using Microsoft.EntityFrameworkCore;

namespace Library.Shared.Data;

public class LibraryDbContext(DbContextOptions<LibraryDbContext> options) : DbContext(options)
{
    public DbSet<Book> Books => Set<Book>();
    public DbSet<BookCopy> BookCopies => Set<BookCopy>();
    public DbSet<User> Users => Set<User>();
    public DbSet<Reservation> Reservations => Set<Reservation>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<Book>(e =>
        {
            e.Property(x => x.Title).HasMaxLength(300).IsRequired();
            e.Property(x => x.Author).HasMaxLength(200).IsRequired();
            e.Property(x => x.Isbn).HasMaxLength(20).IsRequired();
            e.HasIndex(x => x.Isbn).IsUnique();
        });

        b.Entity<BookCopy>(e =>
        {
            e.Property(x => x.Barcode).HasMaxLength(40).IsRequired();
            e.HasIndex(x => x.Barcode).IsUnique();
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Version).IsConcurrencyToken();
            e.HasOne(x => x.Book).WithMany(x => x.Copies).HasForeignKey(x => x.BookId);
            e.HasIndex(x => new { x.BookId, x.Status });
        });

        b.Entity<User>(e =>
        {
            e.Property(x => x.FullName).HasMaxLength(200).IsRequired();
            e.Property(x => x.Email).HasMaxLength(200).IsRequired();
            e.Property(x => x.PasswordHash).HasMaxLength(300).IsRequired();
            e.HasIndex(x => x.Email).IsUnique();
        });

        b.Entity<Reservation>(e =>
        {
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Note).HasMaxLength(500);
            e.Property(x => x.CorrelationId).HasMaxLength(64);
            e.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId);
            e.HasOne(x => x.Book).WithMany().HasForeignKey(x => x.BookId);
            e.HasIndex(x => x.UserId);
            e.HasIndex(x => new { x.UserId, x.BookId, x.Status });
        });
    }
}
