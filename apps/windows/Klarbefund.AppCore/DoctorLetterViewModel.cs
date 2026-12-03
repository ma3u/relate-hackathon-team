#nullable enable

using Klarbefund.Windows.HealthGraph;

namespace Klarbefund.Windows.AppCore;

public sealed class DoctorLetterViewModel
{
    public string? SelectedRiskId { get; set; }
    public DoctorLetterDetail Detail { get; set; } = DoctorLetterDetail.Brief;
    public string Language { get; set; }
    public DoctorLetter? CurrentLetter { get; private set; }
    public string CurrentHtml { get; private set; } = string.Empty;
    public string CurrentMarkdown { get; private set; } = string.Empty;

    public DoctorLetterViewModel(string language = "en")
    {
        Language = string.Equals(language, "de", StringComparison.OrdinalIgnoreCase) ? "de" : "en";
    }

    public IReadOnlyList<(string Id, string Name)> Refresh(AppController controller)
    {
        var risks = controller.GetAvailableRisks(Language);
        var variant = string.IsNullOrEmpty(SelectedRiskId)
            ? DoctorLetterVariant.Gp()
            : DoctorLetterVariant.Specialist(SelectedRiskId, risks.FirstOrDefault(r => r.Id == SelectedRiskId).Name);

        CurrentLetter = controller.BuildDoctorLetter(variant, Detail, Language);
        if (CurrentLetter is not null)
        {
            CurrentHtml = CurrentLetter.ToHtml();
            CurrentMarkdown = CurrentLetter.ToMarkdown();
        }
        else
        {
            CurrentHtml = Graph3DOfflinePage.BuildMessageHtml(Strings.T("Your health graph is not open yet. Send your reports from your phone first.", Language));
            CurrentMarkdown = string.Empty;
        }
        return risks;
    }
}
