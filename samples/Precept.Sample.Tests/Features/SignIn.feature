@web
Feature: Signing in
	Exercises the Precept.Web module against a page served by the in-process stub.

@smoke
Scenario: The sign-in page loads
	When I open the sign-in page
	Then the heading should say "Sign in"

Scenario Outline: Signing in with different credentials
	Given I am on the sign-in page
	When I sign in as "<username>" with password "<password>"
	Then the page should say "<message>"

	Examples:
		| username | password   | message             |
		| ada      | analytical | Welcome, ada!       |
		| ada      | wrong      | Invalid credentials |
		| mallory  | analytical | Invalid credentials |
