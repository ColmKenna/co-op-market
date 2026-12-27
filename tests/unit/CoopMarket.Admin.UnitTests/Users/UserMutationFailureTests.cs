using Duende.IdentityServer.Services;
using CoopMarket.Services.AuditLogs;
using CoopMarket.Services.Users;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using Moq;

namespace CoopMarket.Admin.UnitTests.Users;

public sealed class UserMutationFailureTests
{
    private static readonly UserId Target = UserId.Create("target");
    private readonly Mock<IIdentityUserAdministrationStore> _store = new(MockBehavior.Strict);
    private readonly Mock<IAuditWriter> _audit = new();
    private readonly UserDetailsService _service;

    public UserMutationFailureTests()
    {
        // These failures must short-circuit before the grants database is accessed.
        _service = new UserDetailsService(_store.Object, null!,
            new ReservedClaimTypePolicy(Options.Create(new IdentityOptions())),
            Mock.Of<IBackChannelLogoutService>(), _audit.Object, new HttpContextAccessor());
    }

    [Theory]
    [InlineData(RoleRemovalStatus.UserNotFound, "User not found.")]
    [InlineData(RoleRemovalStatus.RoleNotFound, "Role not found.")]
    [InlineData(RoleRemovalStatus.SelfDemotionBlocked, "cannot remove your own")]
    [InlineData(RoleRemovalStatus.LastProtectedMemberBlocked, "last SysAdmin")]
    [InlineData(RoleRemovalStatus.ValidationFailed, "Store rejected role")]
    public async Task Should_BeAudited_When_RemoveRoleWithDeniedOutcome(RoleRemovalStatus status, string message)
    {
        _store.Setup(s => s.RemoveRoleAsync(Target, "SysAdmin", "SysAdmin", It.IsAny<UserId?>(), default))
            .ReturnsAsync(new RoleRemovalOutcome(status, "Alice", false, "Store rejected role"));
        var result = await _service.RemoveRoleAsync(Target, "SysAdmin");
        Assert.False(result.Success);
        Assert.Contains(message, result.ErrorMessage);
        VerifyAudit(AuditAction.RemoveRole, AuditOutcome.Denied);
    }

    [Fact]
    public async Task Should_NotDuplicateFailedAudit_When_PostRemovalRevokeUserAccessThrows()
    {
        var failure = new IOException("stamp rotation failed");
        _store.Setup(s => s.RemoveRoleAsync(Target, "Reader", "SysAdmin", It.IsAny<UserId?>(), default))
            .ReturnsAsync(new RoleRemovalOutcome(RoleRemovalStatus.Succeeded, "Alice", true, null));
        _store.Setup(s => s.RotateSecurityStampAsync(new UserActionContext(Target, null), default))
            .ThrowsAsync(failure);

        IOException thrown = await Assert.ThrowsAsync<IOException>(() => _service.RemoveRoleAsync(Target, "Reader"));

        Assert.Same(failure, thrown);
        VerifyAudit(AuditAction.RemoveRole, AuditOutcome.Succeeded);
        VerifyAudit(AuditAction.RevokeUserAccess, AuditOutcome.Failed);
        _audit.Verify(a => a.WriteAsync(It.Is<AdminAuditEvent>(e =>
            e.Action == AuditAction.RemoveRole && e.Outcome == AuditOutcome.Failed),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Should_PreserveError_When_ClaimRejectedByStore()
    {
        var claim = new UserClaim("dept", "Sales");
        _store.Setup(s => s.AddClaimAsync(Target, claim, default))
            .ReturnsAsync(new ClaimMutationOutcome(ClaimMutationStatus.ValidationFailed, "Alice", "Claim rejected"));
        var result = await _service.AddClaimAsync(Target, claim);
        Assert.False(result.Success);
        Assert.Equal("Claim rejected", result.ErrorMessage);
        VerifyAudit(AuditAction.AddClaim, AuditOutcome.Denied);
    }

    [Fact]
    public async Task Should_FailAndAuditDenied_When_StoreRejectsClaimWithoutMessage()
    {
        var claim = new UserClaim("dept", "Sales");
        _store.Setup(s => s.AddClaimAsync(Target, claim, default))
            .ReturnsAsync(new ClaimMutationOutcome(ClaimMutationStatus.ValidationFailed, "Alice", null));

        ClaimChangeResult result = await _service.AddClaimAsync(Target, claim);

        Assert.False(result.Success);
        Assert.Equal("Validation failed.", result.ErrorMessage);
        VerifyAudit(AuditAction.AddClaim, AuditOutcome.Denied);
    }

    [Fact]
    public async Task Should_FailAndAuditDenied_When_StoreRejectsRoleRemovalWithoutMessage()
    {
        _store.Setup(s => s.RemoveRoleAsync(Target, "Reader", "SysAdmin", It.IsAny<UserId?>(), default))
            .ReturnsAsync(new RoleRemovalOutcome(RoleRemovalStatus.ValidationFailed, "Alice", false, null));

        RoleChangeResult result = await _service.RemoveRoleAsync(Target, "Reader");

        Assert.False(result.Success);
        Assert.Equal("Validation failed.", result.ErrorMessage);
        VerifyAudit(AuditAction.RemoveRole, AuditOutcome.Denied);
    }

    [Theory]
    [InlineData("", "val", "Claim type is required.")]
    [InlineData("dept", "   ", "Claim value is required.")]
    [InlineData("role", "SysAdmin", "reserved claim type")]
    public async Task Should_AuditDeniedWithoutCallingStore_When_AddClaimInputInvalid(
        string claimType,
        string claimValue,
        string expectedMessage)
    {
        ClaimChangeResult result = await _service.AddClaimAsync(Target, new UserClaim(claimType, claimValue));

        Assert.False(result.Success);
        Assert.Contains(expectedMessage, result.ErrorMessage);
        VerifyAudit(AuditAction.AddClaim, AuditOutcome.Denied);
        _store.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(ClaimMutationStatus.AlreadyExists, "already assigned")]
    [InlineData(ClaimMutationStatus.UserNotFound, "User not found.")]
    public async Task Should_AuditDenied_When_AddClaimStoreDenies(ClaimMutationStatus status, string expectedMessage)
    {
        var claim = new UserClaim("dept", "Sales");
        _store.Setup(s => s.AddClaimAsync(Target, claim, default))
            .ReturnsAsync(new ClaimMutationOutcome(status, "Alice", null));

        ClaimChangeResult result = await _service.AddClaimAsync(Target, claim);

        Assert.False(result.Success);
        Assert.Contains(expectedMessage, result.ErrorMessage);
        VerifyAudit(AuditAction.AddClaim, AuditOutcome.Denied);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Should_BeAuditedAndRethrown_When_StoreFailure(bool revoke)
    {
        var failure = new IOException();
        var context = new UserActionContext(Target, UserId.Create("admin"));
        _store.Setup(s => s.RotateSecurityStampAsync(context, default)).ThrowsAsync(failure);
        _store.Setup(s => s.RemoveRoleAsync(Target, "Reader", "SysAdmin", It.IsAny<UserId?>(), default)).ThrowsAsync(failure);
        var thrown = await Assert.ThrowsAsync<IOException>(async () =>
        {
            if (revoke) await _service.RevokeUserAccessAsync(context);
            else await _service.RemoveRoleAsync(Target, "Reader");
        });
        Assert.Same(failure, thrown);
        VerifyAudit(revoke ? AuditAction.RevokeUserAccess : AuditAction.RemoveRole, AuditOutcome.Failed);
    }

    [Fact]
    public async Task Should_AuditDeniedWithoutCallingStore_When_ResetPasswordIsBlank()
    {
        PasswordResetResult result = await _service.ResetPasswordAsync(Target, "   ");

        Assert.False(result.Success);
        Assert.Equal("Password is required.", result.ErrorMessage);
        VerifyDeniedAudit(AuditAction.ResetPassword, AuditReasonCode.ValidationFailed, Target.Value,
            "Password is required.");
        _store.VerifyNoOtherCalls();
    }

    public static TheoryData<PasswordResetStatus, AuditReasonCode, string> ResetPasswordDenialCases => new()
    {
        { PasswordResetStatus.UserNotFound, AuditReasonCode.NotFound, "User not found." },
        { PasswordResetStatus.ValidationFailed, AuditReasonCode.ValidationFailed, "Password too weak." }
    };

    [Theory]
    [MemberData(nameof(ResetPasswordDenialCases))]
    public async Task Should_AuditDenied_When_ResetPasswordStoreDenies(
        PasswordResetStatus status,
        AuditReasonCode expectedReasonCode,
        string expectedMessage)
    {
        _store.Setup(s => s.ResetPasswordAsync(Target, "NewPass123!", default))
            .ReturnsAsync(new PasswordResetOutcome(status, "Alice", "Password too weak."));

        PasswordResetResult result = await _service.ResetPasswordAsync(Target, "NewPass123!");

        Assert.False(result.Success);
        Assert.Equal(expectedMessage, result.ErrorMessage);
        VerifyDeniedAudit(AuditAction.ResetPassword, expectedReasonCode, "Alice", expectedMessage);
    }

    public static TheoryData<TwoFactorResetStatus, AuditReasonCode, string> ResetTwoFactorDenialCases => new()
    {
        { TwoFactorResetStatus.UserNotFound, AuditReasonCode.NotFound, "User not found." },
        {
            TwoFactorResetStatus.SelfActionBlocked, AuditReasonCode.SelfAction,
            "Turn off your own two-factor sign-in on your account page."
        },
        { TwoFactorResetStatus.ValidationFailed, AuditReasonCode.ValidationFailed, "Store rejected 2FA reset." }
    };

    [Theory]
    [MemberData(nameof(ResetTwoFactorDenialCases))]
    public async Task Should_AuditDenied_When_ResetTwoFactorStoreDenies(
        TwoFactorResetStatus status,
        AuditReasonCode expectedReasonCode,
        string expectedMessage)
    {
        var context = new UserActionContext(Target, UserId.Create("admin"));
        _store.Setup(s => s.ResetTwoFactorAsync(context, default))
            .ReturnsAsync(new TwoFactorResetOutcome(status, "Alice", "Store rejected 2FA reset."));

        TwoFactorResetResult result = await _service.ResetTwoFactorAsync(context);

        Assert.False(result.Success);
        Assert.Equal(expectedMessage, result.ErrorMessage);
        VerifyDeniedAudit(AuditAction.ResetTwoFactor, expectedReasonCode, "Alice", expectedMessage);
    }

    public static TheoryData<UserSuspendStatus, AuditReasonCode, string, string> SuspendUserDenialCases => new()
    {
        { UserSuspendStatus.UserNotFound, AuditReasonCode.NotFound, "User not found.", "User not found." },
        {
            UserSuspendStatus.SelfActionBlocked, AuditReasonCode.SelfAction,
            "Cannot suspend your own account.", "You cannot suspend your own account."
        },
        {
            UserSuspendStatus.ValidationFailed, AuditReasonCode.ValidationFailed,
            "Failed to suspend user.", "Failed to suspend user."
        }
    };

    [Theory]
    [MemberData(nameof(SuspendUserDenialCases))]
    public async Task Should_AuditDeniedWithExactMessages_When_SuspendUserStoreDenies(
        UserSuspendStatus status,
        AuditReasonCode expectedReasonCode,
        string expectedAuditDetails,
        string expectedResultMessage)
    {
        var context = new UserActionContext(Target, UserId.Create("admin"));
        _store.Setup(s => s.SuspendUserAsync(context, default))
            .ReturnsAsync(new UserSuspendOutcome(status, "Alice"));

        UserSuspendResult result = await _service.SuspendUserAsync(context);

        Assert.False(result.Success);
        Assert.Equal(expectedResultMessage, result.ErrorMessage);
        VerifyDeniedAudit(AuditAction.SuspendUser, expectedReasonCode, "Alice", expectedAuditDetails);
    }

    public static TheoryData<UserDeleteStatus, AuditReasonCode, string, string> DeleteUserDenialCases => new()
    {
        { UserDeleteStatus.UserNotFound, AuditReasonCode.NotFound, "User not found.", "User not found." },
        {
            UserDeleteStatus.SelfActionBlocked, AuditReasonCode.SelfAction,
            "Cannot delete your own account.", "You cannot delete your own account."
        },
        {
            UserDeleteStatus.ValidationFailed, AuditReasonCode.ValidationFailed,
            "Failed to delete user.", "Failed to delete user."
        }
    };

    [Theory]
    [MemberData(nameof(DeleteUserDenialCases))]
    public async Task Should_AuditDeniedWithExactMessages_When_DeleteUserStoreDenies(
        UserDeleteStatus status,
        AuditReasonCode expectedReasonCode,
        string expectedAuditDetails,
        string expectedResultMessage)
    {
        var context = new UserActionContext(Target, UserId.Create("admin"));
        _store.Setup(s => s.DeleteUserAsync(context, default))
            .ReturnsAsync(new UserDeleteOutcome(status, "Alice"));

        UserDeleteResult result = await _service.DeleteUserAsync(context);

        Assert.False(result.Success);
        Assert.Equal(expectedResultMessage, result.ErrorMessage);
        VerifyDeniedAudit(AuditAction.DeleteUser, expectedReasonCode, "Alice", expectedAuditDetails);
    }

    public static TheoryData<SecurityStampRotationStatus, AuditReasonCode, string, string> RevokeAccessDenialCases => new()
    {
        { SecurityStampRotationStatus.UserNotFound, AuditReasonCode.NotFound, Target.Value, "User not found." },
        {
            SecurityStampRotationStatus.SelfActionBlocked, AuditReasonCode.SelfAction, "Alice",
            "You cannot revoke your own access from this page. Ask another administrator to do this if needed."
        }
    };

    [Theory]
    [MemberData(nameof(RevokeAccessDenialCases))]
    public async Task Should_AuditDenied_When_RevokeUserAccessStoreDenies(
        SecurityStampRotationStatus status,
        AuditReasonCode expectedReasonCode,
        string expectedTargetName,
        string expectedMessage)
    {
        var context = new UserActionContext(Target, UserId.Create("admin"));
        _store.Setup(s => s.RotateSecurityStampAsync(context, default))
            .ReturnsAsync(new SecurityStampRotationOutcome(status, "Alice"));

        UserAccessRevokeResult result = await _service.RevokeUserAccessAsync(context);

        Assert.False(result.Success);
        Assert.Equal(expectedMessage, result.ErrorMessage);
        VerifyDeniedAudit(AuditAction.RevokeUserAccess, expectedReasonCode, expectedTargetName, expectedMessage);
    }

    private void VerifyAudit(AuditAction action, AuditOutcome outcome) =>
        _audit.Verify(a => a.WriteAsync(It.Is<AdminAuditEvent>(e => e.Action == action && e.Outcome == outcome &&
            e.TargetId == Target.Value), It.IsAny<CancellationToken>()), Times.Once);

    private void VerifyDeniedAudit(AuditAction action, AuditReasonCode reasonCode, string targetName, string details) =>
        _audit.Verify(a => a.WriteAsync(It.Is<AdminAuditEvent>(e =>
            e.Action == action &&
            e.Outcome == AuditOutcome.Denied &&
            e.ReasonCode == reasonCode &&
            e.TargetId == Target.Value &&
            e.TargetName == targetName &&
            e.Details == details), It.IsAny<CancellationToken>()), Times.Once);
}
