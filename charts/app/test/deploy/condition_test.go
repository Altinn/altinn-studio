package deploy

import "testing"

func TestConditionHolds(t *testing.T) {
	env := map[string]string{"PUSH_APPS_OCI_IMAGE": "false", "APP_OWNER": "staf"}
	for condition, want := range map[string]bool{
		"":                true,
		"eq('yes', 'no')": false,
		"and(succeeded(), ne(variables['PUSH_APPS_OCI_IMAGE'], 'false'))": false,
		"and(succeeded(), eq(variables['APP_OWNER'], 'STAF'))":            true,
		"eq(variables['UNSET'], '')":                                      true,
		"or(eq('a', 'b'), not(eq('a', 'b')))":                             true,
	} {
		got, err := ConditionHolds(condition, env)
		if err != nil || got != want {
			t.Errorf("%q: got %v, %v, want %v", condition, got, err, want)
		}
	}
}

// A condition the harness does not know fails, so a step cannot run or be skipped unlike in a deploy.
func TestConditionHoldsRejectsWhatItDoesNotKnow(t *testing.T) {
	for _, condition := range []string{
		"startsWith(variables['APP_OWNER'], 's')",
		"eq(variables['APP_OWNER'], 'staf')) garbage",
		"variables['APP_OWNER']",
		"eq('a')",
		"and(succeeded())",
	} {
		if _, err := ConditionHolds(condition, map[string]string{}); err == nil {
			t.Errorf("%q is accepted", condition)
		}
	}
}
