public abstract class UIElementDataBaseApplication
{
    public string StatusName;

    protected UIElementDataBaseApplication(string statusName)
    {
        StatusName = statusName;
    }

    public abstract UIStatusRowTypeApplication UIStatusRowTypeApplication { get; }
}

public class TextElementDataApplication : UIElementDataBaseApplication
{
    public string Text;
    public bool Visible { get; }

    public TextElementDataApplication(string statusName, string text, bool visible = true) : base(statusName)
    {
        Text = text;
        Visible = visible;
    }

    public override UIStatusRowTypeApplication UIStatusRowTypeApplication => UIStatusRowTypeApplication.Text;
}

public class GaugeElementDataApplication : UIElementDataBaseApplication
{
    public float Max;
    public float Current;
    public string GaugeText;

    public GaugeElementDataApplication(string statusName, int max) : base(statusName)
    {
        Max = max;
    }

    public override UIStatusRowTypeApplication UIStatusRowTypeApplication => UIStatusRowTypeApplication.Gauge;
}

public class StorageElementDataApplication : GaugeElementDataApplication
{
    public ResourceTypeDomain ResourceTypeDomain;
    public bool Warning;

    public StorageElementDataApplication(string statusName, int max) : base(statusName, max)
    {
    }

    public override UIStatusRowTypeApplication UIStatusRowTypeApplication => UIStatusRowTypeApplication.Storage;
}
