namespace OMTS.Domain.Enums;

/// <summary>
/// How an order came to the cooperative ("Nguồn đặt"). It is set by the client, never picked: an order made on the web is <see cref="Web"/>, one that came through Zalo (a trader's purchase request or the Mini App) is
/// <see cref="Phone"/>. <see cref="App"/> and <see cref="AtPort"/> are kept for the orders stored with them and for clients that still send them. The stored source never changes when an order is edited.
/// </summary>
public enum SalesOrderSource
{
    App,
    Phone,
    AtPort,
    Web,
}
