import { describe, expect, it } from "vitest";
import { erasureSummary } from "./Privacy";

describe("erasureSummary", () => {
  it("lists only what was erased, with plurals", () => {
    expect(
      erasureSummary({
        mode: "Full",
        emails: 1,
        mpesaPayments: 3,
        bankDetailChanges: 0,
        integrationEvents: 0,
        etimsSubmissions: 2,
        auditEntries: 7,
      }),
    ).toBe(
      "Erased from 1 email, 3 M-Pesa payments, 2 eTIMS submissions, 7 history entries.",
    );
  });

  it("says so when nothing else was held", () => {
    expect(
      erasureSummary({
        mode: "ContactDetails",
        emails: 0,
        mpesaPayments: 0,
        bankDetailChanges: 0,
        integrationEvents: 0,
        etimsSubmissions: 0,
        auditEntries: 0,
      }),
    ).toBe("Nothing else held needed erasing.");
  });
});
