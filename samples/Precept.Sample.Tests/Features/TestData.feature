@testdata
Feature: Test data
	Exercises the Precept.TestData module: data sets that change with the environment,
	values generated per scenario, records created through the API and removed afterwards,
	and a pool of accounts leased to one scenario at a time.

@smoke
Scenario: A user comes from the environment's data set
	# 'ada' is what testdata.local.json says, and local is the default environment. Run with
	# PRECEPT_ENVIRONMENT=staging and the same step reads admin@staging.example from testdata.json.
	When I read the "admin" user from test data
	Then the username should be "ada"

Scenario: Generated values hold still for the length of a scenario
	When I read the "new" client from test data
	Then the client email should end with "@example.test"
	And reading the same client again gives the same email
	And asking for another client gives a different email

Scenario: Values are generated from the shape the data file asks for
	When I read the "van" vehicle from test data
	Then the plate should look like "AB-###-CD"
	And the vehicle should have been registered in the past

Scenario: A client created for a scenario exists while it runs
	When I create a client through the API
	Then the client should exist in the API

Scenario: The client is gone once the scenario that created it has ended
	Then the client created earlier should no longer exist

Scenario: A pooled account is leased for the scenario
	When I lease a driver from the pool
	Then the driver should be one of the two in the pool

Scenario: A value written in the feature file is expanded like one in a data file
	# With "ExpandTestDataTokens": true in precept.json's Reqnroll section, Precept.Reqnroll expands
	# {{tokens}} in step arguments before the step runs, so a scenario can name what it creates
	# without every step having to call TestData.Resolve. {{unique}} is the same value throughout
	# one scenario, which is what lets the Then steps find what the When made.
	When I note the brand "Autotest_{{unique}}"
	Then the noted brand should start with "Autotest_" and carry a generated suffix
	And the brand "Autotest_{{unique}}" should be the noted one
	And these brands should all be the noted one:
		| brand               |
		| Autotest_{{unique}} |
		| Autotest_{{unique}} |
