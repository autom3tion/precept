@screenplay
Feature: Signing in, as a cast
	The same page as SignIn.feature, written as people rather than as pages. Each actor drives a
	browser session of their own, which is what lets two users act in one scenario.

	Tagged @screenplay rather than @web: the hook on @web starts the test's default session, and an
	actor opens one of their own, so these scenarios would pay for a browser context nobody uses.

Scenario: An actor is greeted by name
	Given ada has opened the sign-in page
	When ada signs in with the password "analytical"
	Then ada should see "Welcome, ada!"

Scenario: Two users act at the same moment and each sees their own result
	Given ada has opened the sign-in page
	And mallory has opened the sign-in page
	When ada signs in with the password "analytical" while mallory signs in with the password "guessing"
	Then ada should see "Welcome, ada!"
	And mallory should see "Invalid credentials"

Scenario: An actor fills the form in and signs in from the keyboard
	Given ada has opened the sign-in page
	When ada chooses the "Editor" role and asks to be remembered
	And ada signs in with the password "analytical" using the keyboard
	Then ada should see "Welcome, ada!"
	And ada should have the preferences "editor, remembered"

Scenario: The scenario names the user once and then calls them the user
	Given the "ada" user has opened the sign-in page
	When the user signs in with the password "analytical"
	Then the user should see "Welcome, ada!"
