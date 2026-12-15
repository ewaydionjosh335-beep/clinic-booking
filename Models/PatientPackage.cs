using System.ComponentModel.DataAnnotations;

namespace ClinicBooking.Models;

public enum PackageSessionState
{
    None = 0,
    Reserved = 1,
    Consumed = 2,
    Released = 3
}

public class PatientPackage
{
    public int Id { get; set; }

    public int PackageTemplateId { get; set; }
    public PackageTemplate? PackageTemplate { get; set; }

    public int PatientId { get; set; }
    public Patient? Patient { get; set; }

    [Required, StringLength(120)]
    public string PackageName { get; set; } = string.Empty;

    public int TotalSessions { get; set; }
    public int ReservedSessions { get; set; }
    public int ConsumedSessions { get; set; }

    public DateOnly AssignedDate { get; set; }
    public DateOnly ExpiresOn { get; set; }

    [Required, StringLength(256)]
    public string AssignedBy { get; set; } = string.Empty;

    public DateTime AssignedAtUtc { get; set; }

    public bool IsCancelled { get; set; }

    [StringLength(500)]
    public string? CancellationReason { get; set; }

    [StringLength(256)]
    public string? CancelledBy { get; set; }

    public DateTime? CancelledAtUtc { get; set; }

    public ICollection<Appointment> Appointments { get; set; } = [];

    public int RemainingSessions => Math.Max(0, TotalSessions - ReservedSessions - ConsumedSessions);
}
