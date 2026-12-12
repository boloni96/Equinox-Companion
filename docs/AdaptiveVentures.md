# Adaptive Ventures

Open `/ventures`. The existing Retainers and Planner tabs still control which retainers work and which assignments they use. Preparation, Sustainability and Expert Delivery are in the same window.

## Start with one character

1. Open the retainer list on the character's home world. Preparation also offers Scan character and Scan selected. Select visible respects the account, name, world and Regulars filters. A scan needs a verified login and access to a bell.
2. Expand the character. Recommend classes fills blank proposals only. Choose Skip for any retainer you want to leave alone. The displayed level cap comes from the character's level for that specific job.
3. Check the starter list on the logged-in character. Bring the missing main hands or use the explicit purchase button to visit the Old Gridania suppliers. If a supplier does not offer the exact item at the expected price, buy it manually. Teleport fees are separate.
4. Select the characters and use Prepare selected. Check the confirmation. Companion verifies the live retainer and will not reset an existing class, cancel a venture or replace an equipped weapon. A separate purchase run is needed on each character missing equipment. Later equipment upgrades are manual.
5. On Retainers, enable your preferred assignments. Choose Level up to train toward the character's level. A lock excludes the retainer from temporary Quick Exploration. Collect only and finished plans do not count toward future spending.
6. In Sustainability, expand one character and check Override defaults. Enable adaptive management, Venture purchases and native Expert Delivery there. Check the protected seal amount. A new install keeps purchasing and delivery off. Defaults affect other characters without an override on this client.
7. Review Expert Delivery on that character. Mark valuable items with Protect. Try one character run before Always ON. The at-bell shortcut never travels to the Grand Company.

## Supply rules

| Default | Meaning |
| --- | --- |
| 24 hours | Maximum purchase target. The actual purchase may be smaller. |
| Below 8 hours | Try to replenish using available Company Seals above the protected amount. |
| Below 4 hours | Allow temporary helpers if purchased stock and eligible deliveries cannot cover the shortfall. |
| Back to 8 hours | Resume saved work at the next assignment. Never cancel an active venture. |
| 1 hour | Hold this reserve. Completed rewards can still be collected. |

The estimate is based on normal enabled work. A targeted assignment costs one Venture. Quick Exploration costs two. The calculation uses an observed timer where available, otherwise the task data and the retainer's level. For example, five one-hour targeted assignments and five Quick Explorations cost 15 Ventures per hour. A balance of 137 covers about 9h 08m. The same balance covers about 6h 51m with ten Quick Explorations.

Company Seal purchases cost 200 seals each. Defaults keep 10,000 seals and limit purchases to 99 per batch and 500 per character per UTC day. Other currencies are never spent. Travel and starter gear can cost gil. The market lookup never buys gear.

## Recovery and protection

- Temporary helpers are chosen from unlocked, eligible Repeat and Saved plan retainers. Combat gets first preference. A helper keeps its class. A saved plan holds its position while the temporary assignment runs. Changes to the saved work take priority.
- The initial trial aims for two Quick results per round. After eight recorded results, the helper calculation uses seals earned from Quick gear over the past seven days, including empty returns. It stops adding helpers if the measured yield does not cover their cost. Recovery is not guaranteed.
- Quick Exploration can bring back items other than gear. With insufficient seals or equipment and no spendable Ventures, earn seals on that character or supply eligible equipment. The dashboard shows the shortfall.
- By default, delivery considers only fresh venture gear verified in a previously empty bag slot, with no duplicate copy. The broader bag option is separate. Armoury gear, gear sets, protected items and modified equipment stay excluded. The officer's list determines final eligibility.
- A zero market ceiling protects all marketable gear. A positive ceiling still needs a fresh manual home-market check, at least three recent sales, and both asking price and median at or below the ceiling. Unverified or expensive items stay in bags.
- If a transaction cannot be verified, check the current prompt, balances and inventory. Only clear the review flag in Expert Delivery once you have checked the result. An unmatched confirmation is left for manual review. Automatic confirmation text currently targets English game menus.
- Paired plans and timers continue using Journal. Spending permissions, locks, local receipts, recovery state and statistics are stored on this client. Keep a character on the same client during recovery.

## Live checks

After updating, verify a bell scan, one starter class, one selected non-marketable turn-in and a small restock before enabling wider runs. Confirm that a protected item stays in the bag, the seal reserve holds, and the original plan step resumes after recovery. The build tests exercise the decision rules. Only a game session can verify menus, inventory updates and routes.
