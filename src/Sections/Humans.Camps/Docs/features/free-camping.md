<!-- freshness:triggers
  src/Sections/Humans.Camps/**
-->
<!-- freshness:flag-on-change
  Camping declaration, confirmation, privacy, event resources or admin access changes.
-->

# Camping plans and Free Camping

People arrange their stay with camps outside Humans. A camp lead confirms what someone has declared. Free campers can find one another without forming a camp or taking on camp roles.

## Tell people where I am camping

On my own profile, with a ticket for the active event, I can select a camp for that event, choose free camping or decline to answer. The choice is editable. Declining dismisses the prompt for that event. A new event starts unanswered.

- A named choice uses the existing lead confirmation process. Active and Full camps for this event are eligible. An existing confirmation for that season suffices. Pending requests stay out of community displays. Switching choices withdraws the previous pending request.
- Free camping takes effect immediately. It needs no lead confirmation and creates no membership, roles or Early Entry rights.
- Changing what I share cannot remove a role or an Early Entry grant.

## Choose who sees my plan

Private is the default. The audience grows only through the camper's choice.

| Choice | Who else can see it |
|---|---|
| Private | Leads and admins responsible for the named camp, or holders of `FreeCamping.Manage` for free camping |
| My camp | Also confirmed campers in that camp for this event, or other free campers at this event |
| Everyone signed in | Anyone signed in to Humans |

No answer, a declined answer or a missing ticket yields no community listing. Anonymous visitors never see declarations. A withdrawn or rejected confirmation stops sharing. A new confirmation cannot revive an old sharing choice.

Apply the same audience to personal camp labels and directories. Check the viewer on each read. Never share a filtered result between viewers. Keep operational role assignments separate.

## Find resources

Visitors can read the first-time guide, follow the external Free Water Project sign-up link and see where to pitch a tent once a map is available. The links belong to the selected event and must never carry over. Only signed-in viewers see the directory, filtered to campers sharing with them.

An admin with `FreeCamping.Manage` can update each event's optional links and guide in Settings → Free Camping. Both links require HTTPS and allow up to 2,048 characters each. Additional guidance is plain text up to 8,000 characters. Assignment is through the existing system role permissions page. Free Camping needs no new role.

## Records

[Camps](../Camps.md) owns the event settings and the optional personal answer, keyed by event and human. Include choices in personal data exports and erasure. Keep the survivor's choice on account merge and reset any transferred choice to private.
