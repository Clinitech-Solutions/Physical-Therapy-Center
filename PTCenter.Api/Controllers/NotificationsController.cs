using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using PTCenter.Domain.Entities;
using PTCenter.Infrastructure.Persistence;
using PTCenter.Infrastructure.Services;

namespace PTCenter.Api.Controllers;

[ApiController]
[Route("api/notifications")]
[Authorize(Roles = "Receptionist,Senior,Doctor,Ceo,Admin,Owner")]
public class NotificationsController(ApplicationDbContext db) : ControllerBase
{
    private string Actor => User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "";
    private IQueryable<Notification> Mine => db.Notifications.Where(n => n.UserId == Actor && n.Title.StartsWith(BookingService.AssessmentReminderPrefix));

    private async Task<object> BadgeAsync() => new { unread = await Mine.CountAsync(n => !n.IsRead), through = await Mine.Select(n => (int?)n.Id).MaxAsync() ?? 0 };

    [HttpGet("badge")]
    public async Task<IActionResult> Badge() => Ok(await BadgeAsync());

    [HttpGet]
    public async Task<IActionResult> List(bool unread = false, string? category = null, int? before = null, int limit = 20)
    {
        limit = Math.Clamp(limit, 1, 100);
        var query = Mine.AsNoTracking();
        if (unread) query = query.Where(n => !n.IsRead);
        if (!string.IsNullOrEmpty(category) && category != "clinical") query = query.Where(n => false);
        var total = await query.CountAsync();
        if (before.HasValue) query = query.Where(n => n.Id < before);
        var rows = await query.OrderByDescending(n => n.Id).Take(limit + 1).ToListAsync();
        return Ok(new { items = rows.Take(limit).Select(n => new { n.Id, kind = "AssessmentClosureRequired", n.CreatedAt,
            readAt = n.IsRead ? n.UpdatedAt ?? n.CreatedAt : (DateTime?)null, itemCount = 1, amount = (decimal?)null }),
            nextBefore = rows.Count > limit ? rows[limit - 1].Id : (int?)null, total, badge = await BadgeAsync() });
    }

    [HttpPut("{id:int}/read")]
    public async Task<IActionResult> Read(int id)
    {
        var row = await Mine.SingleOrDefaultAsync(n => n.Id == id);
        if (row == null) return NotFound();
        row.IsRead = true;
        await db.SaveChangesAsync();
        return Ok(await BadgeAsync());
    }

    public record ReadAllRequest(int Through);
    [HttpPut("read-all")]
    public async Task<IActionResult> ReadAll(ReadAllRequest request)
    {
        foreach (var row in await Mine.Where(n => n.Id <= request.Through && !n.IsRead).ToListAsync()) row.IsRead = true;
        await db.SaveChangesAsync();
        return Ok(await BadgeAsync());
    }

    [HttpGet("{id:int}/target")]
    public async Task<IActionResult> Target(int id)
    {
        var row = await Mine.AsNoTracking().SingleOrDefaultAsync(n => n.Id == id);
        if (row == null) return NotFound();
        var key = row.Title[BookingService.AssessmentReminderPrefix.Length..].Split(':');
        if (key.Length != 2 || !int.TryParse(key[1], out var targetId)) return NotFound();
        if (key[0] == "appointment")
        {
            var visit = await db.Appointments.AsNoTracking().Where(a => a.Id == targetId && a.SeniorId == Actor).Select(a => new {
                appointmentId = a.Id, a.PatientId, patientName = a.Patient.ApplicationUser.FullName,
                kind = a.AppointmentType, state = a.Status.ToString(), startsAt = a.StartTime }).SingleOrDefaultAsync();
            return visit == null ? NotFound() : Ok(new { type = "appointments", visits = new[] { visit } });
        }
        // Legacy drafts have no visit; the assigned senior can open the existing assessment record.
        var assessment = await db.Assessments.AsNoTracking().Where(a => a.Id == targetId && a.SeniorId == Actor)
            .Select(a => new { a.Id, a.PatientId }).SingleOrDefaultAsync();
        return assessment == null ? NotFound() : Ok(new { type = "assessment", assessmentId = assessment.Id, assessment.PatientId });
    }
}
