# Triage Labels

The skills speak in terms of five canonical triage roles. This file maps those roles to the actual label strings used in this repo's issue tracker.

| Label in mattpocock/skills | Label in our tracker | Meaning                                  |
| --------------------------- | --------------------- | ----------------------------------------- |
| `needs-triage`               | `状态：待评估`         | Maintainer needs to evaluate this issue   |
| `needs-info`                 | `状态：等待信息`       | Waiting on reporter for more information  |
| `ready-for-agent`            | `状态：智能体就绪`     | Fully specified, ready for an AFK agent   |
| `ready-for-human`            | `状态：人类就绪`       | Requires human implementation             |
| `wontfix`                    | `状态：忽视`           | Will not be actioned                      |

When a skill mentions a role (e.g. "apply the AFK-ready triage label"), use the corresponding label string from this table.

Edit the right-hand column to match whatever vocabulary you actually use.

## Additional labels (not part of the five canonical roles)

| Label in our tracker | Meaning                                                                     |
| ---------------------- | ---------------------------------------------------------------------------- |
| `状态：待拆片`         | Issue is too large or underspecified — needs to be broken down into smaller child tickets before work can start. Precedes turning the issue into a `/wayfinder` map (see `issue-tracker.md`'s Wayfinding operations). |

These don't map to a skill-defined role, so skills that speak in the five canonical roles should ignore this label. It's here purely so its meaning is documented.
