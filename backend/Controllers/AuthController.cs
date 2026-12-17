using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Hosting;
using SameDaySocialApp.Application.Dto;
using SameDaySocialApp.Application.Services;

namespace SameDaySocialApp.Controllers;

[ApiController]
[Route("api/auth")]
[EnableRateLimiting("auth")]
public sealed class AuthController(AuthService authService, JwtService jwtService) : ControllerBase
{
    [HttpPost("register")]
    public async Task<ActionResult<ApiResponse<RegistrationStartResponse>>> Register([FromBody] RegisterRequest request, CancellationToken cancellationToken)
    {
        var result = await authService.RegisterAsync(
            request.ToCommand(),
            cancellationToken);
        return ToActionResult(result);
    }

    [HttpPost("register/confirm")]
    public async Task<ActionResult<ApiResponse<AuthUserResponse>>> ConfirmRegistration(
        [FromBody] RegistrationConfirmRequest request,
        CancellationToken cancellationToken)
    {
        var result = await authService.ConfirmRegistrationAsync(new ConfirmRegistrationCommand(request.Email, request.Code), cancellationToken);
        if (!result.Success) return ToActionResult(result);
        var token = jwtService.IssueToken(result.Data!.UserId, result.Data.Nickname);
        return ApiResponse<AuthUserResponse>.Ok(result.Data with { Token = token });
    }

    [HttpPost("login")]
    public async Task<ActionResult<ApiResponse<AuthUserResponse>>> Login([FromBody] LoginRequest request, CancellationToken cancellationToken)
    {
        var result = await authService.LoginAsync(new LoginCommand(request.Email, request.Password, request.Restore), cancellationToken);
        if (!result.Success) return ToActionResult(result);
        var token = jwtService.IssueToken(result.Data!.UserId, result.Data.Nickname);
        return ApiResponse<AuthUserResponse>.Ok(result.Data with { Token = token });
    }

    [HttpPost("google")]
    public async Task<ActionResult<ApiResponse<AuthUserResponse>>> GoogleLogin(
        [FromBody] GoogleLoginHttpRequest request,
        [FromServices] GoogleAuthService googleAuth,
        CancellationToken cancellationToken)
    {
        if (!googleAuth.IsConfigured)
        {
            return BadRequest(ApiResponse<AuthUserResponse>.Fail("GOOGLE_NOT_CONFIGURED", "尚未設定 Google 登入"));
        }

        var info = await googleAuth.VerifyIdTokenAsync(request.IdToken);
        if (info == null)
        {
            return Unauthorized(ApiResponse<AuthUserResponse>.Fail("INVALID_GOOGLE_TOKEN", "Google 登入驗證失敗，請重新登入"));
        }

        var result = await authService.GoogleLoginAsync(request.ToCommand(info), cancellationToken);
        if (!result.Success) return ToActionResult(result);
        var token = jwtService.IssueToken(result.Data!.UserId, result.Data.Nickname);
        return ApiResponse<AuthUserResponse>.Ok(result.Data with { Token = token });
    }

    [HttpPost("facebook")]
    public async Task<ActionResult<ApiResponse<AuthUserResponse>>> FacebookLogin(
        [FromBody] FacebookLoginHttpRequest request,
        [FromServices] FacebookAuthService facebookAuth,
        CancellationToken cancellationToken)
    {
        if (!facebookAuth.IsConfigured)
        {
            return BadRequest(ApiResponse<AuthUserResponse>.Fail("FACEBOOK_NOT_CONFIGURED", "尚未設定 Facebook 登入"));
        }

        var info = await facebookAuth.VerifyAccessTokenAsync(request.AccessToken, cancellationToken);
        if (info == null)
        {
            return Unauthorized(ApiResponse<AuthUserResponse>.Fail("INVALID_FACEBOOK_TOKEN", "Facebook 登入驗證失敗，請重新登入"));
        }

        var result = await authService.FacebookLoginAsync(request.ToCommand(info), cancellationToken);
        if (!result.Success) return ToActionResult(result);
        var token = jwtService.IssueToken(result.Data!.UserId, result.Data.Nickname);
        return ApiResponse<AuthUserResponse>.Ok(result.Data with { Token = token });
    }

    [HttpPost("password-reset/request")]
    public async Task<ActionResult<ApiResponse<PasswordResetRequestResponse>>> RequestPasswordReset(
        [FromBody] PasswordResetRequest request,
        CancellationToken cancellationToken)
    {
        var result = await authService.RequestPasswordResetAsync(request.Email, cancellationToken);
        return ToActionResult(result);
    }

    [HttpPost("password-reset/verify")]
    public async Task<ActionResult<ApiResponse<PasswordResetVerifyResponse>>> VerifyPasswordReset(
        [FromBody] PasswordResetVerifyRequest request,
        CancellationToken cancellationToken)
    {
        var result = await authService.VerifyPasswordResetCodeAsync(request.Email, request.Code, cancellationToken);
        return ToActionResult(result);
    }

    [HttpPost("password-reset/confirm")]
    public async Task<ActionResult<ApiResponse<AuthUserResponse>>> ConfirmPasswordReset(
        [FromBody] PasswordResetConfirmRequest request,
        CancellationToken cancellationToken)
    {
        var result = await authService.ConfirmPasswordResetAsync(
            new ConfirmPasswordResetCommand(request.Email, request.Code, request.NewPassword, request.ConfirmPassword),
            cancellationToken);
        if (!result.Success) return ToActionResult(result);
        var token = jwtService.IssueToken(result.Data!.UserId, result.Data.Nickname);
        return ApiResponse<AuthUserResponse>.Ok(result.Data with { Token = token });
    }

    private ActionResult<ApiResponse<T>> ToActionResult<T>(AuthServiceResult<T> result)
    {
        if (result.Success) return ApiResponse<T>.Ok(result.Data!);
        return BadRequest(ApiResponse<T>.Fail(result.Code!, result.Message!));
    }
}

// Birthday：完整的出生年月日（yyyy-MM-dd），新版必送。BirthYear 是舊版 App 唯一送得出來的，
// 兩個都留著，哪一個算數由 AuthService.ValidateRegister 決定（有生日就以生日為準）。
public sealed record RegisterRequest(string Nickname, string Email, string Password, string ConfirmPassword, string BirthYear, string Gender, bool TermsAccepted, string? Birthday = null)
{
    public RegisterCommand ToCommand()
        => new(Nickname, Email, Password, ConfirmPassword, BirthYear, Gender, TermsAccepted, Birthday);
}
public sealed record RegistrationConfirmRequest(string Email, string Code);
// Restore：帳號在刪除寬限期內時，登入會回 ACCOUNT_PENDING_DELETION；使用者在確認框按「復原」後
// 前端帶 Restore = true 再打一次，才會真的取消刪除並登入。三支登入端點同一套
public sealed record LoginRequest(string Email, string Password, bool Restore = false);
// TermsAccepted／Birthday（yyyy-MM-dd 的出生年月日）：第一次用社群帳號登入（＝註冊）時，前端在確認畫面收齊後
// 帶著同一張憑證再打一次。登入既有帳號不需要，所以有預設值——已上架的版本只送憑證。
//
// ToCommand 把兩個來源合在一起：身分（email、名字）只信驗證過的憑證，
// 同意與年次來自使用者。獨立成一個方法是為了測得到——憑證驗證要打 Google／Facebook，
// 測試裡過不去，但「這兩欄有沒有真的被帶進去」不該因此沒人看著：
// 漏接的話新使用者會永遠卡在確認畫面，而登入既有帳號一切正常，很難發現。
public sealed record GoogleLoginHttpRequest(string IdToken, bool TermsAccepted = false, string? Birthday = null, bool Restore = false)
{
    public GoogleLoginCommand ToCommand(GoogleUserInfo verified)
        => new(verified.Email, verified.Name, TermsAccepted, Birthday, Restore);
}

public sealed record FacebookLoginHttpRequest(string AccessToken, bool TermsAccepted = false, string? Birthday = null, bool Restore = false)
{
    public FacebookLoginCommand ToCommand(FacebookUserInfo verified)
        => new(verified.Email, verified.Name, TermsAccepted, Birthday, Restore);
}
public sealed record PasswordResetRequest(string Email);
public sealed record PasswordResetVerifyRequest(string Email, string Code);
public sealed record PasswordResetConfirmRequest(string Email, string Code, string NewPassword, string ConfirmPassword);
