---
name: Membership shows through Governance's one pill
description: "Showing whether someone is a Colaborador or Asociado on any page: render Governance's membership pill view component. Other sections never read the tier to display it."
---

Every page that shows a person's membership renders Governance's membership pill view component. The component shows nothing when the person is not in the association, so the calling section never reads the tier and never branches on it.

**Why:** Peter, 2026-12-02, asking why anything outside Governance needs to know who is in the association: the places that only display it "should all be using that same pill as a view component. If the person isn't in the association, the view component is empty."

**How to apply:** No tier field on another section's view model or DTO for display. A section that needs the tier to decide something (the Surveys audience for Asociados) reads it through Governance's contract; that is a real use, and each new one needs a reason.
