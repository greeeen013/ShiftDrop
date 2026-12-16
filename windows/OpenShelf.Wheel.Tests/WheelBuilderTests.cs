using System.Reflection;
using OpenShelf.Core;

namespace OpenShelf.Wheel.Tests;

public class WheelBuilderTests
{
    /// <summary>Stands in for a service these tests don't look at.</summary>
    public class Nothing : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? method, object?[]? args) =>
            method!.ReturnType is { IsValueType: true } type && type != typeof(void) ? Activator.CreateInstance(type) : null;
    }

    private sealed class Catalog(WheelContent convert) : IWheelCatalog
    {
        public WheelContent Convert(IReadOnlyList<string> paths) => convert;
        public WheelContent Tools(IReadOnlyList<string> paths) => new([]);
    }

    private static WheelModel Build(WheelContent convert, bool single)
    {
        var builder = new WheelBuilder(DispatchProxy.Create<IShelfService, Nothing>(), DispatchProxy.Create<IToastService, Nothing>(), new Catalog(convert),
            single ? DispatchProxy.Create<IPreferences, Nothing>() : null);
        return builder.Build(WheelKind.Convert, [@"C:\a.step"]);
    }

    private static readonly WheelEntry Zip = new("convert.zip", "ZIP", _ => Task.CompletedTask);

    [Fact]
    public void AMessageAboveALoneZipIsShownInBothLayouts()
    {
        var content = new WheelContent([Zip], "STEP needs Mayo");
        Assert.Equal("STEP needs Mayo", Build(content, single: false).Name);
        var category = Build(content, single: true).Items.Single(i => i.Id == "category.convert");
        Assert.Equal("Convert", category.Title);
        Assert.Equal("STEP needs Mayo", category.Submenu!().Title);
    }

    [Fact]
    public void WithoutAMessageTheWheelKeepsItsName()
    {
        Assert.Equal("Convert", Build(new WheelContent([Zip]), single: false).Name);
        Assert.Equal("Convert", Build(new WheelContent([Zip]), single: true).Items.Single(i => i.Id == "category.convert").Submenu!().Title);
        Assert.Equal("Convert", Build(new WheelContent([], "Nothing to convert these to"), single: false).Name);
    }
}
