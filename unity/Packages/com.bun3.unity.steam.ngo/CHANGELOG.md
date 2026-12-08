# Changelog

## [0.1.1] - 2026-12-08

- The host no longer logs "Steam rejected a reliable send (k_EResultInvalidParam)" for a client that just disconnected. Sends to a connection already closed by the peer are dropped until NGO polls its queued disconnect.

## [0.1.0] - 2026-10-12

- Add the Steam Datagram Relay peer-to-peer NGO transport.
