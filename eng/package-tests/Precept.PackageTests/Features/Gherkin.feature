@package
Feature: Gherkin, installed from packages

    Scenario: A scenario from a feature file becomes a Precept test
        Given a calculator
        When I add 2 and 3
        Then the result is 5

    Scenario: The steps a scenario ran become the test's own output
        Given a calculator
        When I add 2 and 3
        Then the steps that ran are recorded on the test

    Scenario Outline: Examples rows become separate test cases
        Given a calculator
        When I add <left> and <right>
        Then the result is <total>

        Examples:
            | left | right | total |
            | 1    | 1     | 2     |
            | 7    | 8     | 15    |
