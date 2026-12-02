using Microsoft.AspNetCore.Mvc;
using RagWorkspace.Services;
using Microsoft.AspNetCore.Authorization;
using System.Security.Claims;

namespace RagWorkspace.Controllers;

[ApiController]
[Authorize]
[Route("api/projects/{projectId:guid}/chat")]
public sealed class ChatController(RagChatService chatService, ChatSessionService sessionService, WorkspaceAccessService accessService) : ControllerBase
{
    public sealed record AskRequest(string Question, Guid? SessionId = null, int TopK = 5);
    public sealed record CreateSessionRequest(string? Title);

    private bool TryGetUserId(out Guid userId) => Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out userId);

    [HttpGet("sessions")]
    public async Task<IActionResult> ListSessions(Guid projectId, CancellationToken cancellationToken)
    {
        if (!TryGetUserId(out var userId)) return BadRequest(new { error = "Supply a valid X-User-Id header." });
        return Ok(await sessionService.ListAsync(userId, projectId, cancellationToken));
    }

    [HttpPost("sessions")]
    public async Task<IActionResult> CreateSession(Guid projectId, [FromBody] CreateSessionRequest request, CancellationToken cancellationToken)
    {
        if (!TryGetUserId(out var userId)) return BadRequest(new { error = "Supply a valid X-User-Id header." });
        var session = await sessionService.CreateAsync(userId, projectId, request.Title, cancellationToken);
        return session is null ? NotFound() : CreatedAtAction(nameof(GetSessionMessages), new { projectId, sessionId = session.Id }, session);
    }

    [HttpGet("sessions/{sessionId:guid}/messages")]
    public async Task<IActionResult> GetSessionMessages(Guid projectId, Guid sessionId, CancellationToken cancellationToken)
    {
        if (!TryGetUserId(out var userId)) return BadRequest(new { error = "Supply a valid X-User-Id header." });
        var messages = await sessionService.GetMessagesAsync(userId, projectId, sessionId, cancellationToken);
        return messages is null ? NotFound() : Ok(messages);
    }

    [HttpDelete("sessions/{sessionId:guid}")]
    public async Task<IActionResult> DeleteSession(Guid projectId, Guid sessionId, CancellationToken cancellationToken)
    {
        if (!TryGetUserId(out var userId)) return BadRequest(new { error = "Supply a valid X-User-Id header." });
        return await sessionService.DeleteAsync(userId, projectId, sessionId, cancellationToken) ? NoContent() : NotFound();
    }

    [HttpPost]
    public async Task<IActionResult> Ask(Guid projectId, [FromBody] AskRequest request, CancellationToken cancellationToken)
    {
        try
        {
            if (!TryGetUserId(out var userId))
                return BadRequest(new { error = "Supply a valid X-User-Id header." });
            if (await accessService.GetAsync(userId, projectId, cancellationToken) is null)
                return NotFound(new { error = "Workspace was not found." });

            var result = await chatService.AskAsync(userId, projectId, request.Question, request.SessionId, request.TopK, cancellationToken);
            return Ok(result);
        }
        catch (ArgumentException exception) { return BadRequest(new { error = exception.Message }); }
        catch (InvalidOperationException exception) { return StatusCode(StatusCodes.Status503ServiceUnavailable, new { error = exception.Message }); }
    }
}
