namespace ServerGridSample.Data;

public enum TradeSide { Buy, Sell }
public enum TradeStatus { New, Pending, Confirmed, Settled, Cancelled, Failed }

public sealed class Trader
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
}

public sealed class Counterparty
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
}

public sealed class Instrument
{
    public int Id { get; set; }
    public string Ticker { get; set; } = "";
    public string Name { get; set; } = "";
    public string Currency { get; set; } = "";
}

/// <summary>A trade. Trader, counterparty and instrument are shared entities (many trades point at the same one).</summary>
public sealed class Trade
{
    public int Id { get; set; }
    public DateOnly TradeDate { get; set; }
    public DateTime BookedAt { get; set; }
    public int TraderId { get; set; }
    public Trader Trader { get; set; } = null!;
    public string Desk { get; set; } = "";
    public string Region { get; set; } = "";
    public int CounterpartyId { get; set; }
    public Counterparty Counterparty { get; set; } = null!;
    public int InstrumentId { get; set; }
    public Instrument Instrument { get; set; } = null!;
    public TradeSide Side { get; set; }
    public int Quantity { get; set; }
    public decimal Price { get; set; }
    public decimal Notional { get; set; }
    public TradeStatus Status { get; set; }
    public bool IsSettled { get; set; }
    public decimal? Commission { get; set; }
    public string? Notes { get; set; }
}
