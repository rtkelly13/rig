Feature: Workspace restore dry run

  Scenario: Dry run renders planned actions without invoking commands
    Given a workspace plan with one app entry
    When I run restore in dry-run mode
    Then the planned actions are rendered
    And no side-effecting command is invoked
