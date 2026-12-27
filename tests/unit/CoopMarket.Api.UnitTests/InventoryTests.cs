using CoopMarket.Api.Modules.Catalogue;
using CoopMarket.Api.Modules.Catalogue.Data;

namespace CoopMarket.Api.UnitTests;

public sealed class InventoryTests
{
    private readonly Product _item = new()
    {
        Name = "Oil", Description = "Olive", Unit = "litre", Sku = "ABC",
        Reserved = 8, Available = 30, State = ProductState.Paused
    };

    [Fact]
    public void Should_EnforceReservedFloorAndPositiveThreshold()
    {
        Assert.Contains("8", new StockInput("", 7, 10, true).Validate(_item)["reserved"].Single());
        Assert.Empty(new StockInput("", 8, 10, true).Validate(_item));
        var errors = new StockInput("", -1, 0, true).Validate(_item);
        Assert.True(errors.ContainsKey("available"));
        Assert.Equal("Low-stock threshold must be at least 1", errors["lowStockThreshold"].Single());
    }

    [Fact]
    public void Should_AlertOnSellableCrossingAndKeepManualPause()
    {
        bool Set(int available) => new StockInput("", available, 10, true).Apply(_item, DateTimeOffset.UtcNow);
        Assert.False(Set(19));
        Assert.Equal("In stock", _item.StockStatus);
        Assert.True(Set(18));
        Assert.Equal(10, _item.Sellable);
        Assert.Equal("Low stock", _item.StockStatus);
        Assert.False(Set(8));
        Assert.Equal("Out of stock", _item.StockStatus);
        Assert.False(Set(40));
        Assert.Equal(ProductState.Paused, _item.State);
        Assert.True(Set(8));
        Assert.True(_item.AutoHide);
    }
}
