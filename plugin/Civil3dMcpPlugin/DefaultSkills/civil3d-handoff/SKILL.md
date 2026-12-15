---
name: civil3d-handoff
description: Write a handoff note so a fresh palette session can continue the current Civil 3D modeling task with no access to this conversation. Use when the user asks for a handoff, to move to a new session, or says the conversation (context) is getting too long.
---

# Civil 3D session handoff

Write one self-contained note that a new session can start from. The new session sees only this note, so anything left out is lost.

Reply with the note only, as a single block the user can copy. Do not summarize the conversation in order. Do not drop names, handles or numbers to save space. Mark anything you are unsure of as "unverified" instead of stating it as fact.

## The note

1. **Goal**: what we are building or fixing, and the finished state the user wants.
2. **Drawing state**: drawing name, units and coordinate system, and the exact names, handles and layers of every object we created or changed (alignments, profiles, profile views, corridors, surfaces, assemblies, feature lines, styles, label sets).
3. **Decisions**: each design choice and the reason for it, plus what we tried and rejected.
4. **Parameters**: every numeric value and setting in use (stations, offsets, slopes, widths, targets, tolerances, scale, rotation, rebuild or update state).
5. **Working code**: scripts and queries that worked, verbatim. Include one generic final version of any script that was refined over several attempts, not the failed attempts.
6. **API lessons**: Civil 3D API pitfalls hit in this session and how they were fixed. General facts only, with no project, client, drawing, file or person details.
7. **Open items**: what is unfinished, what failed and why, and what needs the user's input.
8. **Next step**: the single action to take first.

## Rules

- Check the drawing before writing items 2 and 4 if there is any doubt that a handle, name or value is still current (read only, with `civil3d_query`).
- Do not make any change to the drawing while writing the handoff.
- Keep project details in this note only. Do not add them to the lessons file.
- After the note, add one line telling the user to start a new session (New) and paste the note as the first message.
