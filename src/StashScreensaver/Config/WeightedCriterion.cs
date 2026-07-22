namespace StashScreensaver.Config;

/// <summary>Which Stash entity a weighted pool criterion filters on.</summary>
public enum CriterionType
{
    Tag,
    Performer,
    Studio
}

/// <summary>
/// One weighted pool criterion (scope §14). WeightPercent is a target share of the pool that
/// should match this criterion — weights are independent, may sum &gt; 100%, and overlap freely.
/// </summary>
public sealed class WeightedCriterion
{
    public CriterionType Type { get; set; } = CriterionType.Tag;
    public int Id { get; set; }
    public double WeightPercent { get; set; }
}
