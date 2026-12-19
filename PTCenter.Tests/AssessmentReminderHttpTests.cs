using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PTCenter.Domain.Entities;
using PTCenter.Domain.Entities.Enums;
using PTCenter.Infrastructure.Persistence;
using Xunit;

namespace PTCenter.Tests;

public class AssessmentReminderHttpTests
{
    [Fact]
    public async Task Reminder_is_durable_scoped_to_assigned_senior_and_opens_existing_visit()
    {
        using var host = new BookingTestHost();
        using var reception = host.CreateClient(new() { BaseAddress = new("https://localhost") });
        await DoctorWorkspaceFixture.SeedAsync(host);
        await ReceptionAccessFixture.LoginAsync(reception);
        int visitId; string senior;
        using (var scope = host.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            senior = await db.Users.Where(u => u.UserName == "clinical.senior").Select(u => u.Id).SingleAsync();
            var visit = new Appointment { PatientId = 1, SeniorId = senior, RoomId = 1, AppointmentType = "Assessment",
                StartTime = new(2030,2,1,10,0,0,DateTimeKind.Utc), EndTime = new(2030,2,1,11,0,0,DateTimeKind.Utc),
                Status = AppointmentStatus.Completed, ActualCheckIn = new(2030,2,1,10,0,0,DateTimeKind.Utc), ActualCheckOut = new(2030,2,1,11,0,0,DateTimeKind.Utc) };
            db.Appointments.Add(visit); await db.SaveChangesAsync(); visitId = visit.Id;
        }
        var reminders = await Task.WhenAll(Enumerable.Range(0,3).Select(_ => reception.PostAsJsonAsync("/api/Bookings/patients/1/assessment-follow-up",new {})));
        Assert.All(reminders, response => Assert.Equal(HttpStatusCode.OK,response.StatusCode));
        Assert.Equal(HttpStatusCode.Conflict,(await reception.PostAsJsonAsync("/api/Bookings/checkout-review/complete",new {})).StatusCode);
        using var assigned = host.CreateClient(new() { BaseAddress = new("https://localhost") });
        await DoctorWorkspaceFixture.LoginAsync(assigned,"clinical.senior");
        Assert.Equal(1,(await assigned.GetFromJsonAsync<JsonElement>("/api/notifications/badge")).GetProperty("unread").GetInt32());
        var page = await assigned.GetFromJsonAsync<JsonElement>("/api/notifications?category=clinical");
        var row = Assert.Single(page.GetProperty("items").EnumerateArray()); var id = row.GetProperty("id").GetInt32();
        Assert.Equal("AssessmentClosureRequired",row.GetProperty("kind").GetString());
        var target = await assigned.GetFromJsonAsync<JsonElement>($"/api/notifications/{id}/target");
        Assert.Equal(visitId,Assert.Single(target.GetProperty("visits").EnumerateArray()).GetProperty("appointmentId").GetInt32());
        Assert.Empty((await assigned.GetFromJsonAsync<JsonElement>("/api/notifications?category=finance")).GetProperty("items").EnumerateArray());
        Assert.Equal(HttpStatusCode.Forbidden,(await assigned.PostAsJsonAsync("/api/Bookings/checkout-review/complete",new {})).StatusCode);
        await DoctorWorkspaceFixture.LoginAsync(assigned,"clinical.otherSenior");
        Assert.Equal(0,(await assigned.GetFromJsonAsync<JsonElement>("/api/notifications/badge")).GetProperty("unread").GetInt32());
        Assert.Equal(HttpStatusCode.NotFound,(await assigned.GetAsync($"/api/notifications/{id}/target")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,(await assigned.PutAsJsonAsync($"/api/notifications/{id}/read",new {})).StatusCode);
        await DoctorWorkspaceFixture.LoginAsync(assigned,"clinical.senior");
        Assert.Equal(HttpStatusCode.OK,(await assigned.PutAsJsonAsync($"/api/notifications/{id}/read",new {})).StatusCode);
        await reception.PostAsJsonAsync("/api/Bookings/patients/1/assessment-follow-up",new {});
        Assert.Equal(0,(await assigned.GetFromJsonAsync<JsonElement>("/api/notifications/badge")).GetProperty("unread").GetInt32());
        Assert.Equal(1,(await assigned.GetFromJsonAsync<JsonElement>("/api/notifications")).GetProperty("total").GetInt32());
        using var anonymous = host.CreateClient(new() { BaseAddress = new("https://localhost") });
        Assert.Equal(HttpStatusCode.Unauthorized,(await anonymous.GetAsync("/api/notifications")).StatusCode);
    }
}
