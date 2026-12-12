---
name: Pages never load images from another site
description: "Showing a member's picture or any image: serve it from Humans. Never link a Google (or other third-party) image during regular use; import it only when the member asks."
---

A page never loads an image from someone else's server during regular use. A member without an uploaded picture gets the initial circle from the shared Human component, not their Google photo.

**Why:** Peter, 2026-12-05, on peterdrier/Humans#2802: "don't load the google photo.. if anything, we could import the google foto for them if they wanted (when editing their own photo) but no direct linking to google photo during regular usage." Hotlinked images leak visits to the third party and break silently when the link goes stale.

**How to apply:** Images come from Humans' own storage. Copying an outside image into Humans happens only when the member asks for it, for example on their own photo editor, never as a bulk copy.
