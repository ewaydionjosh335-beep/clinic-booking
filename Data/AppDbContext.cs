using ClinicBooking.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace ClinicBooking.Data;

public class AppDbContext(DbContextOptions<AppDbContext> options) : IdentityDbContext<IdentityUser>(options)
{
    public DbSet<Patient> Patients => Set<Patient>();
    public DbSet<Doctor> Doctors => Set<Doctor>();
    public DbSet<Appointment> Appointments => Set<Appointment>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.Entity<Patient>(entity =>
        {
            entity.HasIndex(p => p.UserId).IsUnique();
            entity.HasOne(p => p.User)
                .WithMany()
                .HasForeignKey(p => p.UserId)
                .OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<Appointment>(entity =>
        {
            entity.HasIndex(a => new { a.DoctorId, a.StartTime });
            entity.HasIndex(a => new { a.PatientId, a.StartTime });

            entity.HasOne(a => a.Patient)
                .WithMany(p => p.Appointments)
                .HasForeignKey(a => a.PatientId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(a => a.Doctor)
                .WithMany(d => d.Appointments)
                .HasForeignKey(a => a.DoctorId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<Doctor>().HasData(
            new Doctor { Id = 1, FullName = "Dr. Clara Reyes", Specialization = "Family Medicine", Email = "clara.reyes@clinic.example", IsActive = true },
            new Doctor { Id = 2, FullName = "Dr. Marcus Chen", Specialization = "Pediatrics", Email = "marcus.chen@clinic.example", IsActive = true },
            new Doctor { Id = 3, FullName = "Dr. Hannah Patel", Specialization = "Dermatology", Email = "hannah.patel@clinic.example", IsActive = true }
        );

        var seedCreatedAt = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        modelBuilder.Entity<Patient>().HasData(
            new Patient { Id = 1, FirstName = "Liam", LastName = "Carter", Email = "liam.carter@example.com", Phone = "555-0101", DateOfBirth = new DateOnly(1988, 3, 14), CreatedAt = seedCreatedAt },
            new Patient { Id = 2, FirstName = "Maya", LastName = "Brooks", Email = "maya.brooks@example.com", Phone = "555-0102", DateOfBirth = new DateOnly(1995, 7, 22), CreatedAt = seedCreatedAt },
            new Patient { Id = 3, FirstName = "Noah", LastName = "Kim", Email = "noah.kim@example.com", Phone = "555-0103", DateOfBirth = new DateOnly(1979, 11, 5), CreatedAt = seedCreatedAt },
            new Patient { Id = 4, FirstName = "Sofia", LastName = "Morales", Email = "sofia.morales@example.com", Phone = "555-0104", DateOfBirth = new DateOnly(2001, 1, 30), CreatedAt = seedCreatedAt },
            new Patient { Id = 5, FirstName = "Owen", LastName = "Wright", Email = "owen.wright@example.com", Phone = "555-0105", DateOfBirth = new DateOnly(1966, 9, 18), CreatedAt = seedCreatedAt }
        );
    }
}
