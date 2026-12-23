using System.Security.Claims;
using DTO.Gamification;
using DTO.Quiniela;
using Interface.UseCases;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WebApi.Filters;

namespace WebApi.Controllers;

[Authorize]
[ApiController]
[Route("api/[controller]")]
public class QuinielasController : ControllerBase
{
    private readonly IQuinielaApplication _quinielaApplication;

    private readonly IMemberRemovalApplication _memberRemovalApplication;

    public QuinielasController(
        IQuinielaApplication quinielaApplication,
        IMemberRemovalApplication memberRemovalApplication)
    {
        _quinielaApplication = quinielaApplication;
        _memberRemovalApplication = memberRemovalApplication;
    }

    private int GetCurrentUserId()
    {
        var claim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value 
                    ?? User.FindFirst(ClaimTypes.Name)?.Value;
        return int.TryParse(claim, out var id) ? id : 0;
    }

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateQuinielaDto request)
    {
        var userId = GetCurrentUserId();
        if (userId <= 0) return Unauthorized();

        var response = await _quinielaApplication.CreateAsync(userId, request);
        if (!response.isSuccess)
        {
            return BadRequest(response);
        }

        return CreatedAtAction(nameof(GetById), new { id = response.Data.Id }, response);
    }

    [AllowAnonymous]
    [HttpGet("leagues")]
    public async Task<IActionResult> GetLeagues()
    {
        var response = await _quinielaApplication.GetActiveLeaguesAsync();
        return Ok(response);
    }

    [HttpGet]
    public async Task<IActionResult> GetUserQuinielas()
    {
        var userId = GetCurrentUserId();
        if (userId <= 0) return Unauthorized();

        var response = await _quinielaApplication.GetUserQuinielasAsync(userId);
        return Ok(response);
    }

    [HttpGet("{id}")]
    [RequireQuinielaMember(RouteKey = "id")]
    public async Task<IActionResult> GetById(int id)
    {
        var userId = GetCurrentUserId();
        if (userId <= 0) return Unauthorized();

        var response = await _quinielaApplication.GetByIdAsync(id, userId);
        if (!response.isSuccess)
        {
            return NotFound(response);
        }

        return Ok(response);
    }

    [HttpPost("{id}/next-season")]
    public async Task<IActionResult> StartNextSeason(int id, [FromBody] StartNextSeasonDto? request)
    {
        var userId = GetCurrentUserId();
        if (userId <= 0) return Unauthorized();

        var response = await _quinielaApplication.StartNextSeasonAsync(id, userId, request ?? new StartNextSeasonDto());
        if (!response.isSuccess)
        {
            return BadRequest(response);
        }

        return Ok(response);
    }

    [HttpPut("{id}/gamification")]
    public async Task<IActionResult> SetGamification(int id, [FromBody] SetGamificationDto request)
    {
        var userId = GetCurrentUserId();
        if (userId <= 0) return Unauthorized();

        var response = await _quinielaApplication.SetGamificationAsync(id, userId, request.Enabled);
        if (!response.isSuccess)
        {
            return BadRequest(response);
        }

        return Ok(response);
    }

    [HttpPost("join")]
    public async Task<IActionResult> Join([FromBody] JoinQuinielaDto request)
    {
        var userId = GetCurrentUserId();
        if (userId <= 0) return Unauthorized();

        var response = await _quinielaApplication.JoinAsync(userId, request);
        if (!response.isSuccess)
        {
            return BadRequest(response);
        }

        return Ok(response);
    }

    [HttpPatch("{id}/members/{memberId}/payment")]
    public async Task<IActionResult> UpdateMemberPayment(
        int id,
        int memberId,
        [FromBody] UpdateMemberPaymentDto request)
    {
        var userId = GetCurrentUserId();
        if (userId <= 0) return Unauthorized();

        var response = await _quinielaApplication.UpdatePaymentStatusAsync(id, memberId, request.PaidFee, userId);
        if (!response.isSuccess)
        {
            return BadRequest(response);
        }

        return Ok(response);
    }

    [HttpDelete("{id}/members/{memberId}")]
    public async Task<IActionResult> RemoveMember(int id, int memberId, CancellationToken ct = default)
    {
        var userId = GetCurrentUserId();
        if (userId <= 0) return Unauthorized();

        var response = await _memberRemovalApplication.RemoveAsync(id, memberId, userId, ct);
        return response.Data switch
        {
            RemoveMemberStatus.Removed => Ok(response),
            RemoveMemberStatus.NotOwner => StatusCode(StatusCodes.Status403Forbidden, response),
            RemoveMemberStatus.NotFound => NotFound(response),
            RemoveMemberStatus.Failed => StatusCode(StatusCodes.Status500InternalServerError, response),
            _ => BadRequest(response)
        };
    }

    [HttpGet("{id}/claim-links")]
    public async Task<IActionResult> GetClaimLinks(int id)
    {
        var userId = GetCurrentUserId();
        if (userId <= 0) return Unauthorized();

        var originUrl = Request.Headers["Origin"].FirstOrDefault() 
                        ?? $"{Request.Scheme}://{Request.Host}";
        var response = await _quinielaApplication.GetClaimLinksAsync(id, userId, originUrl);
        if (!response.isSuccess)
        {
            return BadRequest(response);
        }

        return Ok(response);
    }
}
