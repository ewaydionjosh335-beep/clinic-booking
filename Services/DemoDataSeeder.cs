using ClinicBooking.Data;
using ClinicBooking.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace ClinicBooking.Services;

public record DemoResetResult(
    string? BackupFilePath,
    int SchedulesSeeded,
    int LeavesSeeded,
    int HolidaysSeeded,
    int AppointmentsSeeded,
    int DependentsSeeded = 0,
    int WaitlistEntriesSeeded = 0);

public static class DemoDataSeeder
{
    public const string DemoPatientEmail = "liam.carter@example.com";
    public const string DemoDoctorEmail = "clara.reyes@clinic.example";
    private const string SeedMarkerReason = "Annual physical checkup";
    private const string DemoDependentFirstName = "Leo";
    private const string DemoDependentLastName = "Carter";

    public static async Task SeedAsync(IServiceProvider services)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
        var config = scope.ServiceProvider.GetRequiredService<IConfiguration>();
        var clock = scope.ServiceProvider.GetRequiredService<ClinicClock>();
        var logger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("DemoDataSeeder");

        await SeedDemoPatientAccountAsync(db, userManager, config, logger);
        await SeedDemoDoctorAccountAsync(db, userManager, config, logger);
        await SeedDemoDependentAsync(db, clock);
        await SeedDemoServicesAsync(db);
        await SeedDemoSchedulesLeavesAndHolidaysAsync(db, clock);
        await SeedDemoAppointmentsAsync(db, clock);
        await SeedDemoWaitlistAsync(db, clock);
    }

    public static async Task<DemoResetResult> ResetDemoDataAsync(
        IServiceProvider services,
        string resolvedConnectionString,
        string contentRootPath,
        CancellationToken cancellationToken = default)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var clock = scope.ServiceProvider.GetRequiredService<ClinicClock>();
        var logger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("DemoDataSeeder");

        string? backupPath = null;
        if (db.Database.IsSqlite() &&
            DatabaseStartupService.TryGetDatabaseFilePath(resolvedConnectionString, contentRootPath, out var dbFilePath) &&
            File.Exists(dbFilePath))
        {
            backupPath = await DatabaseStartupService.BackupSqliteDatabaseAsync(
                dbFilePath,
                clock,
                label: "pre-reset",
                cancellationToken: cancellationToken);
            logger.LogInformation("Created pre-reset backup at {BackupPath}", backupPath);
        }

        // Clear demo scheduling, waitlist, and appointment data while preserving Identity accounts, doctors, patients, and services.
        await using (var tx = await db.Database.BeginTransactionAsync(cancellationToken))
        {
            db.WaitlistEntries.RemoveRange(await db.WaitlistEntries.ToListAsync(cancellationToken));
            db.AppointmentStatusHistories.RemoveRange(await db.AppointmentStatusHistories.ToListAsync(cancellationToken));
            db.Appointments.RemoveRange(await db.Appointments.ToListAsync(cancellationToken));
            db.DoctorSchedules.RemoveRange(await db.DoctorSchedules.ToListAsync(cancellationToken));
            db.DoctorLeaves.RemoveRange(await db.DoctorLeaves.ToListAsync(cancellationToken));
            db.ClinicHolidays.RemoveRange(await db.ClinicHolidays.ToListAsync(cancellationToken));

            // Re-activate base doctors and base services so demo flows work out of the box.
            var baseDoctors = await db.Doctors.Where(d => d.Id >= 1 && d.Id <= 3).ToListAsync(cancellationToken);
            foreach (var doc in baseDoctors)
            {
                doc.IsActive = true;
            }

            var baseServices = await db.ClinicServices.Where(s => s.Id >= 1 && s.Id <= 4).ToListAsync(cancellationToken);
            foreach (var svc in baseServices)
            {
                svc.IsActive = true;
            }

            await db.SaveChangesAsync(cancellationToken);
            await tx.CommitAsync(cancellationToken);
        }

        await IdentitySeeder.SeedAsync(services);
        await SeedAsync(services);

        using var verifyScope = services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<AppDbContext>();
        return new DemoResetResult(
            backupPath,
            await verifyDb.DoctorSchedules.CountAsync(cancellationToken),
            await verifyDb.DoctorLeaves.CountAsync(cancellationToken),
            await verifyDb.ClinicHolidays.CountAsync(cancellationToken),
            await verifyDb.Appointments.CountAsync(cancellationToken),
            await verifyDb.Patients.CountAsync(p => p.GuardianUserId != null, cancellationToken),
            await verifyDb.WaitlistEntries.CountAsync(cancellationToken));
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

    private static async Task SeedDemoDoctorAccountAsync(
        AppDbContext db,
        UserManager<IdentityUser> userManager,
        IConfiguration config,
        ILogger logger)
    {
        var doctor = await db.Doctors.FirstOrDefaultAsync(
            d => d.Email.ToLower() == DemoDoctorEmail);
        if (doctor is null)
        {
            return;
        }

        var existingUser = await userManager.FindByEmailAsync(DemoDoctorEmail);
        if (existingUser is not null)
        {
            if (!await userManager.IsInRoleAsync(existingUser, Roles.Doctor))
            {
                await userManager.AddToRoleAsync(existingUser, Roles.Doctor);
            }

            if (string.IsNullOrEmpty(doctor.UserId) &&
                !await db.Doctors.AnyAsync(d => d.UserId == existingUser.Id))
            {
                doctor.UserId = existingUser.Id;
                await db.SaveChangesAsync();
            }

            return;
        }

        var password = config["SeedUsers:DoctorPassword"];
        if (string.IsNullOrWhiteSpace(password))
        {
            logger.LogWarning(
                "Skipping demo Doctor account ({Email}): user-secret 'SeedUsers:DoctorPassword' is not set.",
                DemoDoctorEmail);
            return;
        }

        var user = new IdentityUser
        {
            UserName = DemoDoctorEmail,
            Email = DemoDoctorEmail,
            EmailConfirmed = true,
            LockoutEnabled = true
        };

        var createResult = await userManager.CreateAsync(user, password);
        if (!createResult.Succeeded)
        {
            var errors = string.Join("; ", createResult.Errors.Select(e => e.Description));
            logger.LogWarning("Could not seed demo Doctor account ({Email}): {Errors}", DemoDoctorEmail, errors);
            return;
        }

        await userManager.AddToRoleAsync(user, Roles.Doctor);
        if (string.IsNullOrEmpty(doctor.UserId))
        {
            doctor.UserId = user.Id;
            await db.SaveChangesAsync();
        }
    }

    private static async Task SeedDemoDependentAsync(AppDbContext db, ClinicClock clock)
    {
        var guardianPatient = await db.Patients
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.Email.ToLower() == DemoPatientEmail && p.UserId != null);
        if (guardianPatient?.UserId is null)
        {
            return;
        }

        var exists = await db.Patients.AnyAsync(p =>
            p.GuardianUserId == guardianPatient.UserId &&
            p.FirstName == DemoDependentFirstName &&
            p.LastName == DemoDependentLastName);
        if (exists)
        {
            return;
        }

        db.Patients.Add(new Patient
        {
            FirstName = DemoDependentFirstName,
            LastName = DemoDependentLastName,
            Email = guardianPatient.Email,
            Phone = guardianPatient.Phone,
            DateOfBirth = new DateOnly(2018, 5, 10),
            UserId = null,
            GuardianUserId = guardianPatient.UserId,
            Relationship = "Child",
            CreatedAt = clock.UtcNow
        });
        await db.SaveChangesAsync();
    }

    private static async Task SeedDemoWaitlistAsync(AppDbContext db, ClinicClock clock)
    {
        if (await db.WaitlistEntries.AnyAsync())
        {
            return;
        }

        var hasPatient1 = await db.Patients.AsNoTracking().AnyAsync(p => p.Id == 1);
        var hasDoctor3 = await db.Doctors.AsNoTracking().AnyAsync(d => d.Id == 3 && d.IsActive);
        var serviceId = await db.ClinicServices
            .AsNoTracking()
            .Where(s => s.Name == "General Consultation" && s.IsActive)
            .Select(s => (int?)s.Id)
            .FirstOrDefaultAsync();

        if (!hasPatient1 || !hasDoctor3 || !serviceId.HasValue)
        {
            return;
        }

        var today = AdjustToClinicDay(clock.Today.ToDateTime(TimeOnly.MinValue), forward: true);
        var preferredDate = DateOnly.FromDateTime(NextClinicDay(today, 2));

        db.WaitlistEntries.Add(new WaitlistEntry
        {
            PatientId = 1,
            DoctorId = 3,
            ClinicServiceId = serviceId.Value,
            PreferredDate = preferredDate,
            Reason = "Dermatology follow-up if an earlier slot opens",
            Status = WaitlistStatus.Active,
            CreatedAtUtc = clock.UtcNow
        });
        await db.SaveChangesAsync();
    }

    private static async Task SeedDemoServicesAsync(AppDbContext db)
    {
        if (await db.ClinicServices.AnyAsync())
        {
            return;
        }

        db.ClinicServices.AddRange(
            new ClinicService { Name = "General Consultation", DurationMinutes = 30, IsActive = true },
            new ClinicService { Name = "Follow-up Visit", DurationMinutes = 15, IsActive = true },
            new ClinicService { Name = "Physical Examination", DurationMinutes = 45, IsActive = true },
            new ClinicService { Name = "Specialist Consultation", DurationMinutes = 60, IsActive = true });
        await db.SaveChangesAsync();
    }

    private static async Task SeedDemoSchedulesLeavesAndHolidaysAsync(AppDbContext db, ClinicClock clock)
    {
        var doctorIds = await db.Doctors.AsNoTracking().Select(d => d.Id).ToHashSetAsync();
        var existingScheduleDoctorIds = await db.DoctorSchedules
            .AsNoTracking()
            .Select(s => s.DoctorId)
            .Distinct()
            .ToHashSetAsync();

        var addedSchedules = false;

        // Dr. Clara Reyes (Id 1): Mon-Fri 08:00-17:00 (break 12:00-13:00), Sat 08:00-15:00 (no break)
        if (doctorIds.Contains(1) && !existingScheduleDoctorIds.Contains(1))
        {
            foreach (var day in ScheduleService.ClinicDays)
            {
                var isSat = day == DayOfWeek.Saturday;
                db.DoctorSchedules.Add(new DoctorSchedule
                {
                    DoctorId = 1,
                    DayOfWeek = day,
                    IsWorkingDay = true,
                    StartTime = new TimeOnly(8, 0),
                    EndTime = isSat ? new TimeOnly(15, 0) : new TimeOnly(17, 0),
                    BreakStartTime = isSat ? null : new TimeOnly(12, 0),
                    BreakEndTime = isSat ? null : new TimeOnly(13, 0)
                });
            }
            addedSchedules = true;
        }

        // Dr. Marcus Chen (Id 2): Mon-Sat 09:00-16:00 (break 12:00-13:00)
        if (doctorIds.Contains(2) && !existingScheduleDoctorIds.Contains(2))
        {
            foreach (var day in ScheduleService.ClinicDays)
            {
                db.DoctorSchedules.Add(new DoctorSchedule
                {
                    DoctorId = 2,
                    DayOfWeek = day,
                    IsWorkingDay = true,
                    StartTime = new TimeOnly(9, 0),
                    EndTime = new TimeOnly(16, 0),
                    BreakStartTime = new TimeOnly(12, 0),
                    BreakEndTime = new TimeOnly(13, 0)
                });
            }
            addedSchedules = true;
        }

        // Dr. Hannah Patel (Id 3): Mon-Fri 09:00-17:00 (break 12:30-13:30), Sat 09:00-15:00 (no break)
        if (doctorIds.Contains(3) && !existingScheduleDoctorIds.Contains(3))
        {
            foreach (var day in ScheduleService.ClinicDays)
            {
                var isSat = day == DayOfWeek.Saturday;
                db.DoctorSchedules.Add(new DoctorSchedule
                {
                    DoctorId = 3,
                    DayOfWeek = day,
                    IsWorkingDay = true,
                    StartTime = new TimeOnly(9, 0),
                    EndTime = isSat ? new TimeOnly(15, 0) : new TimeOnly(17, 0),
                    BreakStartTime = isSat ? null : new TimeOnly(12, 30),
                    BreakEndTime = isSat ? null : new TimeOnly(13, 30)
                });
            }
            addedSchedules = true;
        }

        if (addedSchedules)
        {
            await db.SaveChangesAsync();
        }

        var todayDate = clock.Today;
        var createdAt = clock.UtcNow;

        if (doctorIds.Contains(2) && !await db.DoctorLeaves.AnyAsync())
        {
            var leaveStart = AdjustToClinicDate(todayDate.AddDays(10), forward: true);
            db.DoctorLeaves.Add(new DoctorLeave
            {
                DoctorId = 2,
                StartDate = leaveStart,
                EndDate = leaveStart,
                Reason = "Pediatrics continuing education seminar",
                CreatedAt = createdAt
            });
            await db.SaveChangesAsync();
        }

        if (!await db.ClinicHolidays.AnyAsync())
        {
            var holidayDate = AdjustToClinicDate(todayDate.AddDays(21), forward: true);
            db.ClinicHolidays.Add(new ClinicHoliday
            {
                Date = holidayDate,
                Name = "Clinic Annual Staff Day",
                CreatedAt = createdAt
            });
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

        var services = await db.ClinicServices.AsNoTracking().ToListAsync();
        int? svcGeneral = services.FirstOrDefault(s => s.Name == "General Consultation")?.Id;
        int? svcFollowUp = services.FirstOrDefault(s => s.Name == "Follow-up Visit")?.Id;
        int? svcPhysical = services.FirstOrDefault(s => s.Name == "Physical Examination")?.Id;

        var today = AdjustToClinicDay(clock.Today.ToDateTime(TimeOnly.MinValue), forward: true);
        var todayDate = DateOnly.FromDateTime(today);
        var nextDay1 = NextClinicDay(today, 1);
        var nextDay2 = NextClinicDay(today, 2);
        var prevDay1 = PrevClinicDay(today, 1);
        var prevDay2 = PrevClinicDay(today, 2);
        var prevDay5 = PrevClinicDay(today, 5);
        var createdAt = clock.UtcNow;

        var completedToday = BuildSeedAppointment(2, 2, svcGeneral, today.AddHours(10), 30, "Pediatric wellness follow-up", AppointmentStatus.Completed, createdAt,
            ("Booked", null, AppointmentStatus.Confirmed, $"{IdentitySeeder.DemoStaffEmail} (Staff)", "Booked by clinic staff."),
            ("Checked In", AppointmentStatus.Confirmed, AppointmentStatus.Arrived, $"{IdentitySeeder.DemoStaffEmail} (Staff)", "Checked in (Queue #1)."),
            ("Consultation Started", AppointmentStatus.Arrived, AppointmentStatus.InConsultation, "Dr. Marcus Chen (Doctor)", "Consultation started (Queue #1)."),
            ("Completed", AppointmentStatus.InConsultation, AppointmentStatus.Completed, "Dr. Marcus Chen (Doctor)", "Visit completed."));
        completedToday.QueueDate = todayDate;
        completedToday.QueueNumber = 1;
        completedToday.ArrivedAtUtc = createdAt.AddMinutes(-55);
        completedToday.ConsultationStartedAtUtc = createdAt.AddMinutes(-43); // 12 min wait

        var completedPrev = BuildSeedAppointment(1, 1, svcGeneral, prevDay2.AddHours(10).AddMinutes(30), 30, "Routine lab results review", AppointmentStatus.Completed, createdAt,
            ("Booked", null, AppointmentStatus.Confirmed, $"{IdentitySeeder.DemoStaffEmail} (Staff)", "Booked by clinic staff."),
            ("Checked In", AppointmentStatus.Confirmed, AppointmentStatus.Arrived, $"{IdentitySeeder.DemoStaffEmail} (Staff)", "Checked in (Queue #1)."),
            ("Consultation Started", AppointmentStatus.Arrived, AppointmentStatus.InConsultation, $"{DemoDoctorEmail} (Doctor)", "Consultation started (Queue #1)."),
            ("Completed", AppointmentStatus.InConsultation, AppointmentStatus.Completed, $"{DemoDoctorEmail} (Doctor)", "Visit completed."));
        completedPrev.QueueDate = DateOnly.FromDateTime(prevDay2);
        completedPrev.QueueNumber = 1;
        completedPrev.ArrivedAtUtc = createdAt.AddDays(-2).AddMinutes(-30);
        completedPrev.ConsultationStartedAtUtc = createdAt.AddDays(-2).AddMinutes(-12); // 18 min wait

        var doc1InConsult = BuildSeedAppointment(4, 1, svcGeneral, today.AddHours(9).AddMinutes(30), 30, "Follow-up blood pressure check", AppointmentStatus.InConsultation, createdAt,
            ("Booked", null, AppointmentStatus.Confirmed, $"{IdentitySeeder.DemoStaffEmail} (Staff)", "Confirmed by clinic staff."),
            ("Checked In", AppointmentStatus.Confirmed, AppointmentStatus.Arrived, $"{IdentitySeeder.DemoStaffEmail} (Staff)", "Checked in (Queue #1)."),
            ("Consultation Started", AppointmentStatus.Arrived, AppointmentStatus.InConsultation, $"{DemoDoctorEmail} (Doctor)", "Consultation started (Queue #1)."));
        doc1InConsult.QueueDate = todayDate;
        doc1InConsult.QueueNumber = 1;
        doc1InConsult.ArrivedAtUtc = createdAt.AddMinutes(-24);
        doc1InConsult.ConsultationStartedAtUtc = createdAt.AddMinutes(-10); // 14 min wait

        var doc1Arrived = BuildSeedAppointment(5, 1, svcFollowUp, today.AddHours(10), 15, "Prescription renewal review", AppointmentStatus.Arrived, createdAt,
            ("Booked", null, AppointmentStatus.Confirmed, $"{IdentitySeeder.DemoStaffEmail} (Staff)", "Confirmed by clinic staff."),
            ("Checked In", AppointmentStatus.Confirmed, AppointmentStatus.Arrived, $"{IdentitySeeder.DemoStaffEmail} (Staff)", "Checked in (Queue #2)."));
        doc1Arrived.QueueDate = todayDate;
        doc1Arrived.QueueNumber = 2;
        doc1Arrived.ArrivedAtUtc = createdAt.AddMinutes(-11);

        var doc2Arrived = BuildSeedAppointment(3, 2, svcGeneral, today.AddHours(10).AddMinutes(30), 30, "Child fever evaluation", AppointmentStatus.Arrived, createdAt,
            ("Booked", null, AppointmentStatus.Confirmed, $"{IdentitySeeder.DemoStaffEmail} (Staff)", "Confirmed by clinic staff."),
            ("Checked In", AppointmentStatus.Confirmed, AppointmentStatus.Arrived, $"{IdentitySeeder.DemoStaffEmail} (Staff)", "Checked in (Queue #2)."));
        doc2Arrived.QueueDate = todayDate;
        doc2Arrived.QueueNumber = 2;
        doc2Arrived.ArrivedAtUtc = createdAt.AddMinutes(-7);

        var candidates = new List<Appointment>
        {
            BuildSeedAppointment(1, 1, svcGeneral, today.AddHours(9), 30, SeedMarkerReason, AppointmentStatus.Confirmed, createdAt,
                ("Requested", null, AppointmentStatus.Pending, $"{DemoPatientEmail} (Patient)", "Booking request submitted."),
                ("Confirmed", AppointmentStatus.Pending, AppointmentStatus.Confirmed, $"{IdentitySeeder.DemoStaffEmail} (Staff)", "Confirmed by clinic staff.")),
            doc1InConsult,
            doc1Arrived,
            completedToday,
            doc2Arrived,
            BuildSeedAppointment(3, 3, svcPhysical, today.AddHours(11), 45, "Dermatology rash consultation", AppointmentStatus.Pending, createdAt,
                ("Requested", null, AppointmentStatus.Pending, "noah.kim@example.com (Patient)", "Awaiting clinic confirmation.")),
            BuildSeedAppointment(1, 3, svcGeneral, nextDay1.AddHours(10), 30, "Skin screening follow-up", AppointmentStatus.Pending, createdAt,
                ("Requested", null, AppointmentStatus.Pending, $"{DemoPatientEmail} (Patient)", "Awaiting clinic confirmation.")),
            BuildSeedAppointment(4, 1, svcGeneral, nextDay2.AddHours(10).AddMinutes(30), 30, "Blood pressure review", AppointmentStatus.Confirmed, createdAt,
                ("Booked", null, AppointmentStatus.Confirmed, $"{IdentitySeeder.DemoStaffEmail} (Staff)", "Confirmed by clinic staff.")),
            completedPrev,
            BuildSeedAppointment(1, 2, svcGeneral, prevDay5.AddHours(14), 30, "Flu shot consultation", AppointmentStatus.Cancelled, createdAt,
                ("Requested", null, AppointmentStatus.Pending, $"{DemoPatientEmail} (Patient)", "Booking request submitted."),
                ("Cancelled", AppointmentStatus.Pending, AppointmentStatus.Cancelled, $"{DemoPatientEmail} (Patient)", "Cancelled by patient.")),
            BuildSeedAppointment(5, 1, svcFollowUp, prevDay1.AddHours(13).AddMinutes(30), 15, "Medication refill consult", AppointmentStatus.NoShow, createdAt,
                ("Booked", null, AppointmentStatus.Confirmed, $"{IdentitySeeder.DemoStaffEmail} (Staff)", "Booked by clinic staff."),
                ("No-Show", AppointmentStatus.Confirmed, AppointmentStatus.NoShow, $"{IdentitySeeder.DemoStaffEmail} (Staff)", "Patient did not attend."))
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

    private static Appointment BuildSeedAppointment(
        int patientId,
        int doctorId,
        int? serviceId,
        DateTime startTime,
        int durationMinutes,
        string reason,
        AppointmentStatus status,
        DateTime createdAtUtc,
        params (string Action, AppointmentStatus? From, AppointmentStatus To, string By, string Notes)[] history)
    {
        var appt = new Appointment
        {
            BookingReference = AppointmentService.GenerateBookingReference(),
            PatientId = patientId,
            DoctorId = doctorId,
            ClinicServiceId = serviceId,
            StartTime = startTime,
            EndTime = startTime.AddMinutes(durationMinutes),
            Reason = reason,
            Status = status,
            CreatedAt = createdAtUtc
        };

        var offset = 0;
        foreach (var (action, from, to, by, notes) in history)
        {
            appt.StatusHistory.Add(new AppointmentStatusHistory
            {
                Action = action,
                FromStatus = from,
                ToStatus = to,
                ChangedBy = by,
                Notes = notes,
                ChangedAtUtc = createdAtUtc.AddSeconds(offset++)
            });
        }

        return appt;
    }

    private static DateOnly AdjustToClinicDate(DateOnly date, bool forward) =>
        date.DayOfWeek == DayOfWeek.Sunday ? date.AddDays(forward ? 1 : -1) : date;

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
