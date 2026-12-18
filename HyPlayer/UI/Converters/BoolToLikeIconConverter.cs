namespace HyPlayer.UI.Converters;

public partial class BoolToLikeIconConverter : BoolToLikeConverterBase
{
    protected override string TrueValue => "\uE10B";

    protected override string FalseValue => "\uE0B4";
}
