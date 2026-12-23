using System.Security.Claims;
using DTO.Cards;
using Interface.UseCases;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace WebApi.Controllers;

/// <summary>SPEC-032: álbum, sobres, ajustes de las cartas e imágenes. Las rutas van completas porque el álbum y las imágenes no comparten prefijo.</summary>
[Authorize]
[ApiController]
[Route("api")]
public class CardsController : ControllerBase
{
    private readonly ICardApplication _cardApplication;

    public CardsController(ICardApplication cardApplication)
    {
        _cardApplication = cardApplication;
    }

    private int GetCurrentUserId()
    {
        var claim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value
                    ?? User.FindFirst(ClaimTypes.Name)?.Value;
        return int.TryParse(claim, out var id) ? id : 0;
    }

    [HttpGet("quinielas/{quinielaId:int}/cards")]
    public async Task<IActionResult> GetAlbum(int quinielaId)
    {
        var userId = GetCurrentUserId();
        if (userId <= 0) return Unauthorized();

        var response = await _cardApplication.GetAlbumAsync(quinielaId, userId);
        if (!response.isSuccess) return BadRequest(response);

        return Ok(response);
    }

    [HttpPost("quinielas/{quinielaId:int}/cards/packs/{packId:int}/open")]
    public async Task<IActionResult> OpenPack(int quinielaId, int packId)
    {
        var userId = GetCurrentUserId();
        if (userId <= 0) return Unauthorized();

        var response = await _cardApplication.OpenPackAsync(quinielaId, packId, userId);
        if (!response.isSuccess) return BadRequest(response);

        return Ok(response);
    }

    [HttpPut("quinielas/{quinielaId:int}/cards/settings")]
    public async Task<IActionResult> SetEnabled(int quinielaId, [FromBody] SetCardsEnabledDto request)
    {
        var userId = GetCurrentUserId();
        if (userId <= 0) return Unauthorized();

        var response = await _cardApplication.SetEnabledAsync(quinielaId, userId, request.Enabled);
        if (!response.isSuccess) return BadRequest(response);

        return Ok(response);
    }

    [HttpGet("cards/images/{number:int}")]
    public async Task<IActionResult> GetImage(int number, [FromQuery] bool thumb = false)
    {
        var userId = GetCurrentUserId();
        if (userId <= 0) return Unauthorized();

        var image = await _cardApplication.GetImageAsync(number, thumb);
        if (image == null) return NotFound();

        Response.Headers["Cache-Control"] = "private, max-age=86400";
        return File(image.Data, image.ContentType);
    }
}
