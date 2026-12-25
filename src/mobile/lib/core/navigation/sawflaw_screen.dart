enum SawFlawScreen {
  home('S01', '/s01'),
  photoSource('S02', '/s02'),
  photoPreview('S03', '/s03'),
  submissionPrep('S04', '/s04'),
  analysisResult('S05', '/s05'),
  noDetection('S06', '/s06'),
  locationSelect('S07', '/s07'),
  locationPermissionError('S08', '/s08'),
  photoReceived('S09', '/s09'),
  asyncError('S10', '/s10'),
  howItWorksOverlay('S11', '/s11'),
  howItWorks('S12', '/s12'),
  submissionSummary('S13', '/s13'),
  profile('S14', '/s14'),
  notificationsAll('S15', '/s15'),
  notificationReviewDetail('S16', '/s16'),
  notificationReceivedDetail('S17', '/s17'),
  notificationsReceived('S18', '/s18'),
  notificationsReview('S19', '/s19'),
  signIn('S20', '/s20'),
  signUp('S21', '/s21'),
  activeMap('S22', '/s22'),
  nearbyIssues('S23', '/s23'),
  issueDetail('S24', '/s24'),
  confirmContribution('S25', '/s25'),
  matchingDecision('S26', '/s26'),
  contributionAdded('S27', '/s27'),
  inbox('S28', '/s28'),
  settings('S29', '/s29'),
  differentIssue('S30', '/s30'),
  rephotoRequired('S31', '/s31'),
  notEligible('S32', '/s32'),
  published('S33', '/s33'),
  processingFailed('S34', '/s34'),
  matchPending('S35', '/s35'),
  resolved('S36', '/s36'),
  densityMap('S37', '/s37'),
  contributionsMap('S38', '/s38');

  const SawFlawScreen(this.label, this.route);

  final String label;
  final String route;

  static SawFlawScreen fromRoute(String? route) {
    return SawFlawScreen.values.firstWhere(
      (screen) => screen.route == route,
      orElse: () => SawFlawScreen.home,
    );
  }
}

enum SawFlawTab { home, map, history, profile, admin }
