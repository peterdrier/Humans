<!-- freshness:triggers
  src/Sections/Humans.Scanner/**
-->
<!-- freshness:flag-on-change
  Camera barcode decode (BarcodeDetector + ZXing fallback), /Scanner/Barcode tool, /Scanner/Tickets camera pane + manual entry field, and the never-a-check-in-tool invariant — review when ScannerController, the scanner views, or the scanner JS change.
-->

# Scanner — Barcode

Ticket staff decode a stub with a phone camera or laptop webcam without opening the vendor dashboard. [Scanner.md](../Scanner.md) owns access, decoding, client-only history and the read-only boundary. This tool records no admission decision; [Gate](../../../Humans.Gate/Docs/Gate.md) owns admissions.

## User Stories

### US-S1.1: Decode a ticket barcode on my phone

As a TicketsAdmin, Board member or Admin, I open Barcode, tap Scan, grant camera permission and read the decoded value, format and time. I can follow an HTTP(S) value as a link and stop the camera when finished.

### US-S1.2: Use a laptop webcam

As a TicketsAdmin, I use the same flow from a laptop when a phone is unavailable. The browser decoder or its fallback handles the scan without sending the decoded list to the server.

## Related

The separate `/Scanner/Tickets` tool reads the local ticket snapshot and door context. The [gate-terminal login](gate-terminal-login.md) describes the shared admissions kiosk, which cannot open Scanner routes.
