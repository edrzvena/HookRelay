using System.ComponentModel.DataAnnotations;
using HookRelay.Core.Services;

namespace HookRelay.Web.ViewModels;

public sealed class EndpointFormViewModel
{
    [Required, StringLength(EndpointService.MaxNameLength)]
    public string Name { get; set; } = string.Empty;

    [Required, Display(Name = "Target URL")]
    public string TargetUrl { get; set; } = string.Empty;
}
