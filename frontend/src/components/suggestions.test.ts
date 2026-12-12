import { describe, expect, it } from "vitest";
import { applySuggestion, type AccountSuggestion } from "./AccountSuggestions";

const suggestion: AccountSuggestion = {
  accountId: "a-6300",
  taxCodeId: "t-vat16",
  costCentreId: "cc-ops",
  departmentId: null,
  projectId: null,
  confidence: 0.8,
  uses: 4,
  lastUsed: "2026-03-10",
  reason: "Used on 4 of this party's past lines",
};

describe("applySuggestion", () => {
  it("sets the account and fills only the blanks", () => {
    const line = { accountId: "", taxCodeId: "t-exempt", costCentreId: "", departmentId: "d-1", projectId: "" };
    expect(applySuggestion(line, suggestion)).toEqual({ accountId: "a-6300", taxCodeId: "t-exempt", costCentreId: "cc-ops", departmentId: "d-1", projectId: "" });
  });

  it("takes the usual VAT code when the line has none", () => {
    expect(applySuggestion({ accountId: "", taxCodeId: "" }, suggestion).taxCodeId).toBe("t-vat16");
  });
});
