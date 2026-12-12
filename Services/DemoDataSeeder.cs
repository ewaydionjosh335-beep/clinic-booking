using ClinicBooking.Data;
using ClinicBooking.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace ClinicBooking.Services;

public static class DemoDataSeeder
{
    public const string DemoPatientEmail = "liam.carter@example.com";
    private const string SeedMarkerReason = "Annual physical checkup";

    public static async Task SeedAsync(IServiceProvider services)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
        var config = scope.ServiceProvider.GetRequiredService<IConfiguration>();
        var clock = scope.ServiceProvider.GetRequiredService<ClinicClock>();
        var logger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("DemoDataSeeder");

        await SeedDemoPatientAccountAsync(db, userManager, config, logger);
        await SeedDemoAppointmentsAsync(db, clock);
    }

    private static async Task SeedDemoPatientAccountAsync(
        AppDbContext db,
        UserManager<IdentityUser> userManager,
        IConfiguration config,
        ILogger logger)
    {
        var patient = await db.Patients.FirstOrDefaultAsync(
            p => p.Email.ToLower() == DemoPatientEmail);
        if (patient is null)
        {
            return;
        }

        var existingUser = await userManager.FindByEmailAsync(DemoPatientEmail);
        if (existingUser is not null)
        {
            if (!await userManager.IsInRoleAsync(existingUser, Roles.Patient))
            {
                await userManager.AddToRoleAsync(existingUser, Roles.Patient);
            }

            if (string.IsNullOrEmpty(patient.UserId) &&
                !await db.Patients.AnyAsync(p => p.UserId == existingUser.Id))
            {
                patient.UserId = existingUser.Id;
                await db.SaveChangesAsync();
            }

            return;
        }

        var password = config["SeedUsers:PatientPassword"];
        if (string.IsNullOrWhiteSpace(password))
        {
            logger.LogWarning(
                "Skipping demo Patient account ({Email}): user-secret 'SeedUsers:PatientPassword' is not set.",
                DemoPatientEmail);
            return;
        }

        var user = new IdentityUser
        {
            UserName = DemoPatientEmail,
            Email = DemoPatientEmail,
            EmailConfirmed = true,
            LockoutEnabled = true
        };

        var createResult = await userManager.CreateAsync(user, password);
        if (!createResult.Succeeded)
        {
            var errors = string.Join("; ", createResult.Errors.Select(e => e.Description));
            logger.LogWarning("Could not seed demo Patient account ({Email}): {Errors}", DemoPatientEmail, errors);
            return;
        }

        await userManager.AddToRoleAsync(user, Roles.Patient);
        if (string.IsNullOrEmpty(patient.UserId))
        {
            patient.UserId = user.Id;
            await db.SaveChangesAsync();
        }
    }

    private static async Task SeedDemoAppointmentsAsync(AppDbContext db, ClinicClock clock)
    {
        // Seed demo appointments once; skip if already seeded or base doctors/patients were removed.
        if (await db.Appointments.AnyAsync(a => a.Reason == SeedMarkerReason))
        {
            return;
        }

        var patientIds = await db.Patients.AsNoTracking().Select(p => p.Id).ToHashSetAsync();
        var doctorIds = await db.Doctors.AsNoTracking().Select(d => d.Id).ToHashSetAsync();
        if (!patientIds.IsSupersetOf([1, 2, 3, 4, 5]) || !doctorIds.IsSupersetOf([1, 2, 3]))
        {
            return;
        }

        var today = AdjustToClinicDay(clock.Today.ToDateTime(TimeOnly.MinValue), forward: true);
        var nextDay1 = NextClinicDay(today, 1);
        var nextDay2 = NextClinicDay(today, 2);
        var prevDay1 = PrevClinicDay(today, 1);
        var prevDay2 = PrevClinicDay(today, 2);
        var prevDay5 = PrevClinicDay(today, 5);
        var createdAt = clock.UtcNow;

        var candidates = new List<Appointment>
        {
            new() { BookingReference = AppointmentService.GenerateBookingReference(), PatientId = 1, DoctorId = 1, StartTime = today.AddHours(9), EndTime = today.AddHours(9).AddMinutes(30), Reason = SeedMarkerReason, Status = AppointmentStatus.Confirmed, CreatedAt = createdAt },
            new() { BookingReference = AppointmentService.GenerateBookingReference(), PatientId = 2, DoctorId = 2, StartTime = today.AddHours(10), EndTime = today.AddHours(10).AddMinutes(30), Reason = "Pediatric wellness follow-up", Status = AppointmentStatus.Completed, CreatedAt = createdAt },
            new() { BookingReference = AppointmentService.GenerateBookingReference(), PatientId = 3, DoctorId = 3, StartTime = today.AddHours(11), EndTime = today.AddHours(11).AddMinutes(45), Reason = "Dermatology rash consultation", Status = AppointmentStatus.Confirmed, CreatedAt = createdAt },
            new() { BookingReference = AppointmentService.GenerateBookingReference(), PatientId = 1, DoctorId = 3, StartTime = nextDay1.AddHours(10), EndTime = nextDay1.AddHours(10).AddMinutes(30), Reason = "Skin screening follow-up", Status = AppointmentStatus.Confirmed, CreatedAt = createdAt },
            new() { BookingReference = AppointmentService.GenerateBookingReference(), PatientId = 4, DoctorId = 1, StartTime = nextDay2.AddHours(14), EndTime = nextDay2.AddHours(14).AddMinutes(30), Reason = "Blood pressure review", Status = AppointmentStatus.Confirmed, CreatedAt = createdAt },
            new() { BookingReference = AppointmentService.GenerateBookingReference(), PatientId = 1, DoctorId = 1, StartTime = prevDay2.AddHours(10).AddMinutes(30), EndTime = prevDay2.AddHours(11), Reason = "Routine lab results review", Status = AppointmentStatus.Completed, CreatedAt = createdAt },
            new() { BookingReference = AppointmentService.GenerateBookingReference(), PatientId = 1, DoctorId = 2, StartTime = prevDay5.AddHours(15), EndTime = prevDay5.AddHours(15).AddMinutes(30), Reason = "Flu shot consultation", Status = AppointmentStatus.Cancelled, CreatedAt = createdAt },
            new() { BookingReference = AppointmentService.GenerateBookingReference(), PatientId = 5, DoctorId = 1, StartTime = prevDay1.AddHours(13), EndTime = prevDay1.AddHours(13).AddMinutes(30), Reason = "Medication refill consult", Status = AppointmentStatus.Completed, CreatedAt = createdAt }
        };

        var existing = await db.Appointments
            .AsNoTracking()
            .Where(a => a.Status != AppointmentStatus.Cancelled)
            .Select(a => new { a.DoctorId, a.PatientId, a.StartTime, a.EndTime })
            .ToListAsync();

        foreach (var appt in candidates)
        {
            var collides = existing.Any(e =>
                (e.DoctorId == appt.DoctorId || e.PatientId == appt.PatientId) &&
                AvailabilityService.Overlaps(appt.StartTime, appt.EndTime, e.StartTime, e.EndTime));
            if (!collides)
            {
                db.Appointments.Add(appt);
            }
        }

        await db.SaveChangesAsync();
    }

    private static DateTime AdjustToClinicDay(DateTime date, bool forward) =>
        date.DayOfWeek == DayOfWeek.Sunday ? date.AddDays(forward ? 1 : -1) : date;

    private static DateTime NextClinicDay(DateTime start, int offset)
    {
        var current = start;
        for (var i = 0; i < offset; i++)
        {
            current = AdjustToClinicDay(current.AddDays(1), forward: true);
        }
        return current;
    }

    private static DateTime PrevClinicDay(DateTime start, int offset)
    {
        var current = start;
        for (var i = 0; i < offset; i++)
        {
            current = AdjustToClinicDay(current.AddDays(-1), forward: false);
        }
        return current;
    }
}
