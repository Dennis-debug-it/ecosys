import { useQuery } from "@tanstack/react-query";
import { useSession } from "../auth/session";
import { api } from "./client";

export type Edition = "Essentials" | "Professional" | "Enterprise";

/** Feature keys, as in backend/src/Ecosys.Finance.Api/Auth/Editions.cs. */
export const Feature = {
  Dimensions: "dimensions",
  Budgets: "budgets",
  FixedAssets: "fixed-assets",
  ExpenseClaims: "expense-claims",
  ProjectAccounting: "project-accounting",
  Intercompany: "intercompany",
  Consolidation: "consolidation",
  IntegrationInbox: "integration-inbox",
  Intelligence: "intelligence",
  Suggestions: "suggestions",
  VarianceAnalysis: "variance-analysis",
  Assistant: "assistant",
} as const;

export interface Entitlements {
  edition: Edition;
  features: string[];
}

/** The edition and features of the signed-in user's subscription. The API enforces the same; this only hides what is not included. */
export function useEntitlements() {
  const { session } = useSession();
  const query = useQuery({
    queryKey: ["entitlements", session?.token],
    queryFn: () => api.get<Entitlements>("/api/v1/entitlements"),
    staleTime: Infinity,
    enabled: !!session,
  });
  return {
    edition: query.data?.edition,
    isLoading: query.isPending,
    has: (feature: string) => !!query.data?.features.includes(feature),
  };
}
