# Notifications

Localtest's Notifications emulation copies code from
[altinn-notifications](https://github.com/Altinn/altinn-notifications), as
[Code copied from the platform services](../../README.md#code-copied-from-the-platform-services) describes. When you
copy more of it:

- Adapt the authorization of the controllers, since local requests carry no platform access token.
- Register new services in `Startup.cs`.

The order chain API (`future/orders`) and the shipment status (`future/shipment/{id}`) are the exception: a small
stand-in in `LocalTestNotifications/LocalFutureOrdersController.cs` records orders and reports each shipment as
delivered, or with the outcome a marker in the order's text picks. It refuses an order Notifications' validators refuse,
such as one whose send time has passed, but checks no formats, such as a national identity number's check digits. Like
Notifications, it first asks the app's send condition, and reports a shipment the app says no to as not sent.
`LocalShipmentProcessor.cs` asks it within a second of the send time, as Notifications' scheduled job does, so the
answer does not depend on when the status is read. Anyone who can reach Localtest can place an order, so the question
goes to Localtest itself, and on to the app only through the route of a running app. Replace the stand-in if the real
order chain code is copied in.
