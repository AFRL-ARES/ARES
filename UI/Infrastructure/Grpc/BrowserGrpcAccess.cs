using System.Net;
using Ares.Core;
using Ares.Core.Grpc.Services;
using Ares.Core.Grpc.Services.Notifications;
using Ares.Datamodel;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;

namespace UI.Infrastructure.Grpc;

internal sealed class BrowserGrpcAccess
{
  private const string CorsPolicy = "AresGrpcWebOrigins";
  private const string AresUserPolicy = "AresGrpcAuthenticated";

  public GrpcAccessMode? Mode { get; set; }
  public string? Authority { get; set; }
  public string? Audience { get; set; }
  public string RoleClaimType { get; set; } = "roles";
  public string[] AllowedOrigins { get; set; } = [];

  private GrpcAccessMode EffectiveMode => Mode ?? (AresConfig.DemoMode ? GrpcAccessMode.LoopbackDemo : GrpcAccessMode.Disabled);

  public static void Add(IServiceCollection services, IConfiguration configuration)
  {
    var settings = configuration.GetSection("BrowserGrpc").Get<BrowserGrpcAccess>() ?? new();
    settings.Validate();
    services.AddSingleton(settings);
    services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(options =>
    {
      if(settings.EffectiveMode != GrpcAccessMode.Secured)
        return;
      options.Authority = settings.Authority;
      options.Audience = settings.Audience;
      options.RequireHttpsMetadata = true;
      options.MapInboundClaims = false;
      options.TokenValidationParameters.RoleClaimType = settings.RoleClaimType;
      options.TokenValidationParameters.ClockSkew = TimeSpan.FromMinutes(1);
    });

    services.AddAuthorization(options =>
    {
      options.AddPolicy(AresUserPolicy, policy => policy.RequireAssertion(context =>
        context.Resource is HttpContext http && CanUseSecured(http)));
      options.AddPolicy(AresServerInfoService.StatusAccessPolicy, policy => policy.RequireAssertion(context =>
        context.Resource is HttpContext http &&
        (settings.EffectiveMode == GrpcAccessMode.LoopbackDemo && CanUseDemo(http)
        || settings.EffectiveMode == GrpcAccessMode.Secured && CanUseSecured(http))));
    });
    services.AddCors(options => options.AddPolicy(CorsPolicy, policy => policy
      .WithOrigins(settings.AllowedOrigins)
      .WithMethods("POST")
      .WithHeaders("content-type", "x-grpc-web", "x-user-agent", "grpc-timeout", "authorization", AresNotificationService.ClientIdHeader)
      .WithExposedHeaders("grpc-status", "grpc-message", "grpc-encoding", "grpc-accept-encoding", "grpc-status-details-bin")));
  }

  public void Use(WebApplication app)
  {
    app.UseCors();
    if(EffectiveMode != GrpcAccessMode.Disabled)
    {
      app.Use(async (http, next) =>
      {
        if(http.Request.ContentType?.StartsWith("application/grpc-web", StringComparison.OrdinalIgnoreCase) == true)
        {
          var origin = http.Request.Headers.Origin.ToString();
          var sameOrigin = string.Equals(origin, $"{http.Request.Scheme}://{http.Request.Host}", StringComparison.OrdinalIgnoreCase);
          if((EffectiveMode == GrpcAccessMode.LoopbackDemo && !CanUseDemo(http))
             || (origin.Length > 0 && !sameOrigin && !AllowedOrigins.Contains(origin, StringComparer.OrdinalIgnoreCase)))
          {
            http.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
          }
        }
        await next(http);
      });
      app.UseGrpcWeb();
    }
    app.UseAuthentication();
    app.UseAuthorization();
  }

  public void ConfigureEndpoint(IEndpointConventionBuilder endpoint)
  {
    if(EffectiveMode != GrpcAccessMode.Disabled)
      endpoint.EnableGrpcWeb().RequireCors(CorsPolicy);
    if(EffectiveMode == GrpcAccessMode.Secured)
      endpoint.RequireAuthorization(AresUserPolicy);
  }

  private void Validate()
  {
    if(!Enum.IsDefined(EffectiveMode))
      throw new InvalidOperationException("Unknown BrowserGrpc mode.");
    if(EffectiveMode == GrpcAccessMode.LoopbackDemo && !AresConfig.DemoMode)
      throw new InvalidOperationException("BrowserGrpc LoopbackDemo requires --demo.");
    if(EffectiveMode == GrpcAccessMode.Secured &&
       (!Uri.TryCreate(Authority, UriKind.Absolute, out var issuer) || issuer.Scheme != Uri.UriSchemeHttps
        || string.IsNullOrWhiteSpace(Audience) || string.IsNullOrWhiteSpace(RoleClaimType)))
      throw new InvalidOperationException("Secured BrowserGrpc requires an HTTPS Authority, Audience, and RoleClaimType.");

    foreach(var origin in AllowedOrigins)
    {
      if(!Uri.TryCreate(origin, UriKind.Absolute, out var uri)
         || uri.Scheme is not ("http" or "https")
         || !uri.IsLoopback
         || !string.Equals(origin, uri.GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase))
        throw new InvalidOperationException("BrowserGrpc allowed origins must be exact loopback development origins.");
    }
  }

  private static bool CanUseDemo(HttpContext http)
    => AresConfig.DemoMode && IsLoopback(http.Connection.LocalIpAddress) && IsLoopback(http.Connection.RemoteIpAddress)
      && Uri.TryCreate($"http://{http.Request.Host}", UriKind.Absolute, out var host) && host.IsLoopback
      && !http.Request.Headers.ContainsKey("Forwarded") && !http.Request.Headers.ContainsKey("X-Forwarded-For");

  private static bool IsLoopback(IPAddress? address)
    => address is not null && IPAddress.IsLoopback(address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address);

  private static bool CanUseSecured(HttpContext http)
    => http.Request.IsHttps && http.User.Identity?.IsAuthenticated == true
      && http.User.HasClaim(claim => claim.Type == "sub" && !string.IsNullOrWhiteSpace(claim.Value))
      && (http.User.IsInRole(nameof(AresUserType.AresUser)) || http.User.IsInRole(nameof(AresUserType.AresAdmin)));

}

internal enum GrpcAccessMode
{
  Disabled,
  LoopbackDemo,
  Secured
}
