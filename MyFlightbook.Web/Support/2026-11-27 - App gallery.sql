ALTER TABLE `logbook`.`allowedoauthclients`
ADD COLUMN `promoLive` JSON NULL COMMENT 'Approved partner-gallery promotion (PartnerPromotion as JSON)' AFTER `logo`,
ADD COLUMN `promoPending` JSON NULL COMMENT 'Submitted (or rejected) promotion awaiting action' AFTER `promoLive`,
ADD COLUMN `promoStatus` TINYINT NOT NULL DEFAULT 0 COMMENT '0 = none, 1 = pending review, 2 = rejected' AFTER `promoPending`;
