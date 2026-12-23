using System.Security.Claims;
using Common;
using DTO.Quiniela;
using FluentAssertions;
using Interface.UseCases;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Moq;
using WebApi.Controllers;

namespace PickSportsApi.UnitTests.UseCasesTests;

/// <summary>SPEC-036: códigos HTTP de DELETE /api/quinielas/{id}/members/{memberId}.</summary>
public class QuinielasControllerRemoveMemberTests
{
    private const int QuinielaId = 10, MemberId = 42, UserId = 100;

    private static QuinielasController Controller(Mock<IMemberRemovalApplication> removal, string? userId)
    {
        var claims = userId == null ? Array.Empty<Claim>() : new[] { new Claim(ClaimTypes.NameIdentifier, userId) };
        return new QuinielasController(Mock.Of<IQuinielaApplication>(), removal.Object)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(claims, "test")) },
            },
        };
    }

    [Theory]
    [InlineData(RemoveMemberStatus.Removed, 200)]
    [InlineData(RemoveMemberStatus.NotOwner, 403)]
    [InlineData(RemoveMemberStatus.NotFound, 404)]
    [InlineData(RemoveMemberStatus.OutsideWindow, 400)]
    [InlineData(RemoveMemberStatus.SelfRemoval, 400)]
    [InlineData(RemoveMemberStatus.Failed, 500)]
    public async Task RemoveMember_MapsStatusToHttpCodeWithBody(RemoveMemberStatus status, int expectedCode)
    {
        // Arrange
        var result = new Response<RemoveMemberStatus>
        {
            isSuccess = status == RemoveMemberStatus.Removed,
            Data = status,
            Message = "x",
        };
        var removal = new Mock<IMemberRemovalApplication>();
        removal.Setup(r => r.RemoveAsync(QuinielaId, MemberId, UserId, It.IsAny<CancellationToken>())).ReturnsAsync(result);

        // Act
        var action = await Controller(removal, UserId.ToString()).RemoveMember(QuinielaId, MemberId);

        // Assert
        var objectResult = action.Should().BeAssignableTo<ObjectResult>().Subject;
        objectResult.StatusCode.Should().Be(expectedCode);
        objectResult.Value.Should().BeSameAs(result);
    }

    [Fact]
    public async Task RemoveMember_WithoutUserClaim_ReturnsUnauthorizedWithoutCallingUseCase()
    {
        // Arrange
        var removal = new Mock<IMemberRemovalApplication>(MockBehavior.Strict);

        // Act
        var action = await Controller(removal, null).RemoveMember(QuinielaId, MemberId);

        // Assert
        action.Should().BeOfType<UnauthorizedResult>();
        removal.VerifyNoOtherCalls();
    }

    [Fact]
    public void RemoveMember_UsesDeleteRoute()
    {
        // Arrange
        var method = typeof(QuinielasController).GetMethod(nameof(QuinielasController.RemoveMember))!;

        // Act
        var attribute = method.GetCustomAttributes(typeof(HttpDeleteAttribute), false).Cast<HttpDeleteAttribute>().Single();

        // Assert
        attribute.Template.Should().Be("{id}/members/{memberId}");
    }
}
