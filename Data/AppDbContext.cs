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
    public DbSet<DoctorSchedule> DoctorSchedules => Set<DoctorSchedule>();
    public DbSet<DoctorLeave> DoctorLeaves => Set<DoctorLeave>();
    public DbSet<ClinicHoliday> ClinicHolidays => Set<ClinicHoliday>();
    public DbSet<ClinicService> ClinicServices => Set<ClinicService>();
    public DbSet<ClinicServiceDoctor> ClinicServiceDoctors => Set<ClinicServiceDoctor>();
    public DbSet<GroupSession> GroupSessions => Set<GroupSession>();
    public DbSet<AppointmentStatusHistory> AppointmentStatusHistories => Set<AppointmentStatusHistory>();
    public DbSet<WaitlistEntry> WaitlistEntries => Set<WaitlistEntry>();
    public DbSet<AppointmentFeedback> AppointmentFeedbacks => Set<AppointmentFeedback>();
    public DbSet<FeedbackModerationLog> FeedbackModerationLogs => Set<FeedbackModerationLog>();
    public DbSet<PackageTemplate> PackageTemplates => Set<PackageTemplate>();
    public DbSet<PackageTemplateService> PackageTemplateServices => Set<PackageTemplateService>();
    public DbSet<PatientPackage> PatientPackages => Set<PatientPackage>();
    public DbSet<UserNotificationPreference> UserNotificationPreferences => Set<UserNotificationPreference>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.Entity<Patient>(entity =>
        {
            entity.HasIndex(p => p.UserId).IsUnique();
            entity.HasIndex(p => p.GuardianUserId);
            entity.HasOne(p => p.User)
                .WithMany()
                .HasForeignKey(p => p.UserId)
                .OnDelete(DeleteBehavior.SetNull);
            entity.HasOne(p => p.GuardianUser)
                .WithMany()
                .HasForeignKey(p => p.GuardianUserId)
                .OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<Doctor>(entity =>
        {
            entity.HasIndex(d => d.UserId).IsUnique();
            entity.Property(d => d.ConsultationFeePhp).HasPrecision(10, 2);
            entity.Property(d => d.AcceptingNewPatients).HasDefaultValue(true);
            entity.HasOne(d => d.User)
                .WithMany()
                .HasForeignKey(d => d.UserId)
                .OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<Appointment>(entity =>
        {
            entity.HasIndex(a => a.BookingReference).IsUnique();
            entity.HasIndex(a => new { a.DoctorId, a.StartTime });
            entity.HasIndex(a => new { a.PatientId, a.StartTime });
            entity.HasIndex(a => new { a.Status, a.ReminderSentAtUtc, a.StartTime });
            entity.HasIndex(a => new { a.DoctorId, a.QueueDate, a.QueueNumber }).IsUnique();
            entity.HasIndex(a => new { a.Status, a.StartTime });
            entity.HasIndex(a => a.GroupSessionId);
            entity.HasIndex(a => a.PatientPackageId);
            entity.HasIndex(a => new { a.IsOnline, a.Status, a.MissingLinkReminderSentAtUtc, a.StartTime });
            entity.Property(a => a.IsOnline).HasDefaultValue(false);
            entity.Property(a => a.PackageSessionState).HasDefaultValue(PackageSessionState.None);

            entity.HasOne(a => a.Patient)
                .WithMany(p => p.Appointments)
                .HasForeignKey(a => a.PatientId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(a => a.Doctor)
                .WithMany(d => d.Appointments)
                .HasForeignKey(a => a.DoctorId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(a => a.ClinicService)
                .WithMany(s => s.Appointments)
                .HasForeignKey(a => a.ClinicServiceId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(a => a.GroupSession)
                .WithMany(g => g.Appointments)
                .HasForeignKey(a => a.GroupSessionId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(a => a.PatientPackage)
                .WithMany(pp => pp.Appointments)
                .HasForeignKey(a => a.PatientPackageId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PackageTemplate>(entity =>
        {
            entity.HasIndex(t => t.Name).IsUnique();
            entity.Property(t => t.IsActive).HasDefaultValue(true);
        });

        modelBuilder.Entity<PackageTemplateService>(entity =>
        {
            entity.HasKey(ps => new { ps.PackageTemplateId, ps.ClinicServiceId });

            entity.HasOne(ps => ps.PackageTemplate)
                .WithMany(t => t.CoveredServices)
                .HasForeignKey(ps => ps.PackageTemplateId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(ps => ps.ClinicService)
                .WithMany()
                .HasForeignKey(ps => ps.ClinicServiceId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PatientPackage>(entity =>
        {
            entity.HasIndex(pp => new { pp.PatientId, pp.IsCancelled, pp.ExpiresOn });

            entity.HasOne(pp => pp.PackageTemplate)
                .WithMany(t => t.AssignedPackages)
                .HasForeignKey(pp => pp.PackageTemplateId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(pp => pp.Patient)
                .WithMany()
                .HasForeignKey(pp => pp.PatientId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<GroupSession>(entity =>
        {
            entity.HasIndex(g => new { g.DoctorId, g.StartTime });
            entity.HasIndex(g => new { g.IsCancelled, g.StartTime });

            entity.HasOne(g => g.Doctor)
                .WithMany(d => d.GroupSessions)
                .HasForeignKey(g => g.DoctorId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(g => g.ClinicService)
                .WithMany(s => s.GroupSessions)
                .HasForeignKey(g => g.ClinicServiceId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ClinicService>(entity =>
        {
            entity.HasIndex(s => s.Name).IsUnique();
            entity.Property(s => s.Audience).HasDefaultValue(ServiceAudience.Anyone);
            entity.Property(s => s.ApprovalMode).HasDefaultValue(ServiceApprovalMode.StaffApproval);
            entity.Property(s => s.AllowPatientSelfBooking).HasDefaultValue(true);
            entity.Property(s => s.IsGroupService).HasDefaultValue(false);
            entity.Property(s => s.Mode).HasDefaultValue(ServiceMode.InPerson);
            entity.HasData(
                new ClinicService { Id = 1, Name = "General Consultation", DurationMinutes = 30, IsActive = true },
                new ClinicService { Id = 2, Name = "Follow-up Visit", DurationMinutes = 15, IsActive = true },
                new ClinicService { Id = 3, Name = "Physical Examination", DurationMinutes = 45, IsActive = true },
                new ClinicService { Id = 4, Name = "Specialist Consultation", DurationMinutes = 60, IsActive = true }
            );
        });

        modelBuilder.Entity<ClinicServiceDoctor>(entity =>
        {
            entity.HasKey(sd => new { sd.ClinicServiceId, sd.DoctorId });

            entity.HasOne(sd => sd.ClinicService)
                .WithMany(s => s.ServiceDoctors)
                .HasForeignKey(sd => sd.ClinicServiceId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(sd => sd.Doctor)
                .WithMany(d => d.ServiceDoctors)
                .HasForeignKey(sd => sd.DoctorId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<DoctorSchedule>(entity =>
        {
            entity.HasIndex(s => new { s.DoctorId, s.DayOfWeek }).IsUnique();

            entity.HasOne(s => s.Doctor)
                .WithMany(d => d.Schedules)
                .HasForeignKey(s => s.DoctorId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<DoctorLeave>(entity =>
        {
            entity.HasIndex(l => new { l.DoctorId, l.StartDate, l.EndDate });

            entity.HasOne(l => l.Doctor)
                .WithMany(d => d.Leaves)
                .HasForeignKey(l => l.DoctorId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ClinicHoliday>(entity =>
        {
            entity.HasIndex(h => h.Date).IsUnique();
        });

        modelBuilder.Entity<AppointmentStatusHistory>(entity =>
        {
            entity.HasIndex(h => new { h.AppointmentId, h.ChangedAtUtc });

            entity.HasOne(h => h.Appointment)
                .WithMany(a => a.StatusHistory)
                .HasForeignKey(h => h.AppointmentId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<WaitlistEntry>(entity =>
        {
            entity.HasIndex(w => new { w.DoctorId, w.PreferredDate, w.Status });
            entity.HasIndex(w => new { w.PatientId, w.PreferredDate, w.Status });

            entity.HasOne(w => w.Patient)
                .WithMany(p => p.WaitlistEntries)
                .HasForeignKey(w => w.PatientId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(w => w.Doctor)
                .WithMany()
                .HasForeignKey(w => w.DoctorId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(w => w.ClinicService)
                .WithMany()
                .HasForeignKey(w => w.ClinicServiceId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<AppointmentFeedback>(entity =>
        {
            entity.HasIndex(f => f.AppointmentId).IsUnique();
            entity.HasIndex(f => new { f.DoctorId, f.CreatedAtUtc });
            entity.HasIndex(f => new { f.DoctorId, f.IsHidden, f.CreatedAtUtc });

            entity.HasOne(f => f.Appointment)
                .WithOne(a => a.Feedback)
                .HasForeignKey<AppointmentFeedback>(f => f.AppointmentId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(f => f.Doctor)
                .WithMany(d => d.Feedbacks)
                .HasForeignKey(f => f.DoctorId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(f => f.Patient)
                .WithMany()
                .HasForeignKey(f => f.PatientId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<FeedbackModerationLog>(entity =>
        {
            entity.HasIndex(m => new { m.FeedbackId, m.ChangedAtUtc });

            entity.HasOne(m => m.Feedback)
                .WithMany(f => f.ModerationHistory)
                .HasForeignKey(m => m.FeedbackId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<UserNotificationPreference>(entity =>
        {
            entity.HasIndex(p => new { p.UserId, p.EventType }).IsUnique();
            entity.Property(p => p.EmailEnabled).HasDefaultValue(true);
            entity.Property(p => p.PushEnabled).HasDefaultValue(true);

            entity.HasOne(p => p.User)
                .WithMany()
                .HasForeignKey(p => p.UserId)
                .OnDelete(DeleteBehavior.Cascade);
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
