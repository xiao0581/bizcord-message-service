
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using MessageMicroservice.Application.Interfaces;
using MessageMicroservice.Domain.Entities;
using MessageMicroservice.Messaging;
using MessageMicroservice.Messages;
using MessageMicroservice.Contracts.Requests;

namespace MessageMicroservice.Controllers;

[ApiController]
[Route("api/[controller]")]
public class MessagesController : ControllerBase
{
    private readonly IMessageService _messageService;
    private readonly IMessageClient _messageClient;

    public MessagesController(
        IMessageService messageService,
        IMessageClient messageClient)
    {
        _messageService = messageService;
        _messageClient = messageClient;
    }

    // GET: api/messages
    [HttpGet]
    public IActionResult GetAll(
        [FromHeader(Name = "X-UserId")] string? userId,
        [FromHeader(Name = "X-Role")] string? role)
    {
        Console.WriteLine($"Gateway UserId: {userId}");
        Console.WriteLine($"Gateway Role: {role}");

        var messages = _messageService.GetAll();

        return Ok(messages);
    }

    // GET: api/messages/{id}
    [HttpGet("{id}")]
    public IActionResult GetById(Guid id)
    {
        var message = _messageService.GetById(id);

        if (message == null)
        {
            return NotFound();
        }

        return Ok(message);
    }

    // POST: api/messages
    [HttpPost]
    public async Task<IActionResult> Create(
        CreateMessageRequest request)
    {
        var message = new Message
        {
            ChannelId = request.ChannelId,
            SenderId = request.AuthorId,
            Content = request.Content
        };

        try
        {
            var createdMessage =
                await _messageService.CreateAsync(message);

            return CreatedAtAction(
                nameof(GetById),
                new { id = createdMessage.Id },
                createdMessage
            );
        }
        catch (ArgumentException ex)
        {
            return BadRequest(ex.Message);
        }
    }

    // PUT: api/messages/{id}
    [HttpPut("{id}")]
    public IActionResult Update(Guid id, Message message)
    {
        var updated = _messageService.Update(id, message);

        if (!updated)
        {
            return NotFound();
        }

        return NoContent();
    }

    // DELETE: api/messages/{id}
    [HttpDelete("{id}")]
    public IActionResult Delete(Guid id)
    {
        var deleted = _messageService.Delete(id);

        if (!deleted)
        {
            return NotFound();
        }

        return NoContent();
    }

    // POST: api/messages/publish
    // Restrict direct event publishing to authenticated internal services.
    [HttpPost("publish")]
    [Authorize(Policy = "InternalServiceOnly")]
    public async Task<IActionResult> Publish(MessageSent message)
    {
        await _messageClient.PublishAsync(message);

        return Ok(new
        {
            status = "published",
            message
        });
    }
}
