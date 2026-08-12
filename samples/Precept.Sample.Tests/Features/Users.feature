@api
Feature: Users API
	Exercises the Precept.Api module against the in-process stub service.

@smoke
Scenario: Fetching an existing user
	When I GET "/users/1"
	Then the response status should be 200
	And the response field "name" should be "Ada Lovelace"

Scenario: Fetching a user that does not exist
	When I GET "/users/999"
	Then the response status should be 404
	And the response field "error" should be "User not found"

Scenario: Creating an order
	When I POST to "/orders"
	Then the response status should be 201
	And the response field "status" should be "created"

Scenario Outline: Well-known endpoints answer as documented
	When I GET "<path>"
	Then the response status should be <status>

	Examples:
		| path      | status |
		| /health   | 200    |
		| /users/1  | 200    |
		| /users/999| 404    |
		| /nowhere  | 404    |
