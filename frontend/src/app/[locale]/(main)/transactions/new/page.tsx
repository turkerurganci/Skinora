"use client";

import { useTranslations } from "next-intl";
import { ApiError } from "@/lib/api/client";
import { useAuthStore } from "@/lib/stores/auth-store";
import { useEligibility } from "@/lib/hooks/useEligibility";
import { useTransactionParams } from "@/lib/hooks/useTransactionParams";
import { ErrorState, SignInRequired, Skeleton } from "@/components/common";
import { SuspendedBanner } from "@/components/dashboard";
import { NewTransactionForm } from "@/components/transactions/new";

export default function NewTransactionPage() {
  const t = useTranslations("newTransaction");

  const isAuthenticated = useAuthStore((s) => s.isAuthenticated);
  const isSuspended = useAuthStore((s) => s.isSuspended);

  const eligibility = useEligibility(isAuthenticated);
  const params = useTransactionParams(isAuthenticated);

  const eligibilityAuthError =
    eligibility.error instanceof ApiError && eligibility.error.status === 401;
  const paramsAuthError = params.error instanceof ApiError && params.error.status === 401;

  if (!isAuthenticated || eligibilityAuthError || paramsAuthError) {
    return (
      <SignInRequired title={t("authRequired.title")} message={t("authRequired.description")} />
    );
  }

  // T105a AC4 / 04 §6.7 — a suspended user cannot start a new transaction
  // (a blocked fund-flow action). Show the restriction banner instead of the
  // interactive form; the backend create guard (TransactionCreationService) is
  // the defense-in-depth. Consistent with the dashboard hiding the start button.
  if (isSuspended) {
    return (
      <div className="mx-auto w-full max-w-3xl px-4 py-6">
        <header className="mb-6 space-y-1">
          <h1 className="text-2xl font-semibold tracking-[-0.02em] text-fg sm:text-3xl">
            {t("title")}
          </h1>
          <p className="text-sm text-fg-muted">{t("subtitle")}</p>
        </header>
        <SuspendedBanner />
      </div>
    );
  }

  return (
    <div className="mx-auto w-full max-w-3xl px-4 py-6">
      <header className="mb-6 space-y-1">
        <h1 className="text-2xl font-semibold tracking-[-0.02em] text-fg sm:text-3xl">
          {t("title")}
        </h1>
        <p className="text-sm text-fg-muted">{t("subtitle")}</p>
      </header>

      {eligibility.isLoading || params.isLoading ? (
        <div className="space-y-4">
          <Skeleton className="h-12 w-full" />
          <Skeleton className="h-64 w-full" />
        </div>
      ) : eligibility.isError || params.isError || !eligibility.data || !params.data ? (
        <ErrorState
          title={t("loadError.title")}
          message={t("loadError.message")}
          onRetry={() => {
            eligibility.refetch();
            params.refetch();
          }}
        />
      ) : (
        <NewTransactionForm eligibility={eligibility.data} params={params.data} />
      )}
    </div>
  );
}
