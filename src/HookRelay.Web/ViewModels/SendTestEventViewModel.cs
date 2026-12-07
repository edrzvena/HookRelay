using System.ComponentModel.DataAnnotations;

namespace HookRelay.Web.ViewModels;

public sealed class SendTestEventViewModel
{
    /// <summary>Display only; filled by the controller, never trusted from the form.</summary>
    public Guid EndpointId { get; set; }

    /// <summary>Display only; filled by the controller, never trusted from the form.</summary>
    public string EndpointName { get; set; } = string.Empty;

    /// <summary>Display only; filled by the controller, never trusted from the form.</summary>
    public bool IsPaused { get; set; }

    public string Template { get; set; } = string.Empty;

    [Required]
    public string Body { get; set; } = string.Empty;
}
