# PR approval and framework release handoff

Apply the owner's standing delivery process to authorized implementation work.
Keep the implementation agent responsible through review, protected merge,
package publication and any scoped consumer upgrade. Existing authorization
continues across resumed sessions; pending review is work in progress.

## Verification and independent decision

1. Read `AGENTS.md`, the affected module guidance and current workflow triggers.
   Work on a feature branch from current main. Reproduce defects with the actual
   consumed package, then verify the source fix and compatibility tests.
2. This repository's Publish workflow runs on pull requests and main pushes,
   with publication disabled for PR events. After local verification, the author
   creates the PR to obtain its complete CI evidence. The mandatory platform test
   step executes the whole platform test project, including identity regressions.
3. Verify the author connection. For `niobium-nz` authorship, request `5he11` and
   explicitly invoke a genuinely independent `pr_approver` review agent. Requesting
   that GitHub reviewer alone does not invoke an independent agent review. Use the
   owner's selected review model and reasoning effort (record the actual selection
   in the review evidence; do not claim a model or effort that was not used).
   Provide the exact PR/head, source baseline, tests, and CI without steering
   the verdict. The reviewer independently examines code, security, architecture,
   compatibility, failure/recovery behavior and the evidence relevant to the change.
4. Agent-driven review is the required review executor. Automatic native Codex
   review, if present, is supplementary evidence and does not substitute for the
   independent agent decision or impose an additional wait solely for its quota.
   Review all actual findings and human comments, fix actionable concerns,
   and repeat affected tests, exact-head CI and independent review after changes.
   Required GitHub protection checks remain mandatory.
5. The independent approver verifies its separate authorized `5he11` connection
   and records its own genuine formal current-head approval only after required
   verification is complete and its concerns are resolved. Record the actual
   reviewer model, reasoning effort, exact commit and verification results in
   the decision/handoff. The implementation agent must not self-approve, use
   another account without authorization, or substitute an automatic review for
   this decision. Honor a specific owner decision to approve personally.
   A valid existing current-head approval is sufficient when still applicable;
   do not require another approval merely to resume work.

## Merge, publication and adoption

Verify current main ancestry, resolved threads, required repository protections,
the current-head approval and equality of tested/proposed merge trees. Merge
through GitHub with the verified expected head and all configured protections
satisfied, under the standing authorization. Never push main, weaken protections
or manufacture a status/approval.

Monitor the main Publish run to a terminal conclusion. Check the changed-project
selection and all affected transitive dependent packages, then verify feed
availability and package repository metadata against the actual merge. Follow
[package upgrades](package-upgrades.md) when updating consumers: their existing
higher-level references must resolve the real published release and pass their
own delivery process. A source merge or local candidate package is insufficient.

Record final run/package evidence and limitations on the PR. Report an external
blocker only after a concrete failed handoff or dependency, with the attempted
recovery and next action. Pending review/publication remains active delivery work.
Keep the current task's scope and explicit production-data restrictions intact.
