import { money, parseAmount, sum } from "./format";
import { lineAmounts, rateOn } from "../pages/Documents";
import { decodeToken } from "../auth/session";
import type { TaxCode } from "../api/types";

describe("money", () => {
  it("formats with separators and brackets for negatives", () => {
    expect(money(1234567.5)).toBe("1,234,567.50");
    expect(money(-200)).toBe("(200.00)");
    expect(money(5, 0)).toBe("5");
  });
});

describe("parseAmount", () => {
  it("accepts thousands separators and rejects text", () => {
    expect(parseAmount("1,250.50")).toBe(1250.5);
    expect(parseAmount("")).toBe(0);
    expect(parseAmount("12a")).toBeNaN();
  });
});

describe("sum", () => {
  it("adds in minor units without floating-point drift", () => {
    expect(sum([0.1, 0.2])).toBe(0.3);
    expect(sum([1000.1, 2000.2, 3000.3])).toBe(6000.6);
  });
});

describe("VAT per line", () => {
  const vat: TaxCode = {
    id: "t",
    code: "VAT16",
    name: "VAT 16%",
    kind: "Vat",
    vatTreatment: "Standard",
    isActive: true,
    rates: [
      { effectiveFrom: "2020-01-01", ratePercent: 14 },
      { effectiveFrom: "2021-01-01", ratePercent: 16 },
    ],
  };

  it("uses the rate in force on the document date", () => {
    expect(rateOn(vat, "2020-06-30")).toBe(14);
    expect(rateOn(vat, "2026-01-10")).toBe(16);
    expect(rateOn(undefined, "2026-01-10")).toBe(0);
  });

  it("rounds net and tax per line, half away from zero", () => {
    expect(lineAmounts({ quantity: "3", unitPrice: "33.335", discountPercent: "" }, 16)).toEqual({ net: 100.01, tax: 16 });
    expect(lineAmounts({ quantity: "1", unitPrice: "0.03125", discountPercent: "" }, 16)).toEqual({ net: 0.03, tax: 0 });
    expect(lineAmounts({ quantity: "10", unitPrice: "1,000", discountPercent: "10" }, 16)).toEqual({ net: 9000, tax: 1440 });
  });
});

describe("decodeToken", () => {
  const encode = (claims: object) => `x.${btoa(JSON.stringify(claims)).replace(/=+$/, "")}.y`;

  it("reads user, tenant and permissions", () => {
    const session = decodeToken(encode({ sub: "ann@example.com", tenant_id: "t-1", permission: ["finance.ledger.view", "finance.cash.manage"], exp: 2_000_000_000 }));
    expect(session).toMatchObject({ userId: "ann@example.com", tenantId: "t-1", permissions: ["finance.ledger.view", "finance.cash.manage"] });
  });

  it("accepts a single permission and refuses tokens without a tenant", () => {
    expect(decodeToken(encode({ sub: "a", tenant_id: "t", permission: "finance.*" }))?.permissions).toEqual(["finance.*"]);
    expect(decodeToken(encode({ sub: "a" }))).toBeNull();
    expect(decodeToken("garbage")).toBeNull();
  });
});
