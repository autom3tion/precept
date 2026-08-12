@calculator
Feature: Calculator
	A calculator that adds numbers, used here to prove that Gherkin scenarios
	run on Precept's own runner.

Background:
	Given a clean calculator

@smoke
Scenario: Adding two numbers
	Given I have entered 50 into the calculator
	And I have entered 70 into the calculator
	When I press add
	Then the result should be 120 on the screen

Scenario Outline: Adding many pairs of numbers
	Given I have entered <left> into the calculator
	And I have entered <right> into the calculator
	When I press add
	Then the result should be <total> on the screen

	Examples:
		| left | right | total |
		| 1    | 2     | 3     |
		| 10   | 20    | 30    |
		| -5   | 5     | 0     |

@ignore
Scenario: A scenario tagged ignore is skipped
	Given I have entered 1 into the calculator
	When I press add
	Then the result should be 999 on the screen

Scenario: An unimplemented step is reported as pending
	Given a clean calculator
	When I ask the calculator to do something nobody implemented
	Then the result should be 0 on the screen
